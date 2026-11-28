using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace FlowAutomatico;

public interface ISecretStore
{
    void Save(string name, string secret);
    string? Load(string name);
    void Delete(string name);
    IReadOnlyList<string> Values();
}

public sealed class MemorySecretStore : ISecretStore
{
    readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    public void Save(string name, string secret) => _values[name] = secret;
    public string? Load(string name) => _values.TryGetValue(name, out var value) ? value : null;
    public void Delete(string name) => _values.Remove(name);
    public IReadOnlyList<string> Values() => _values.Values.Where(v => !string.IsNullOrEmpty(v)).ToList();
}

public sealed class WindowsCredentialStore : ISecretStore
{
    const uint Generic = 1;
    const uint PersistLocalMachine = 2;

    public void Save(string name, string secret)
    {
        var bytes = Encoding.UTF8.GetBytes(secret);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new NativeCredential
            {
                Type = Generic,
                TargetName = Target(name),
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = blob,
                Persist = PersistLocalMachine,
                UserName = Environment.UserName
            };
            if (!CredWrite(ref credential, 0))
                throw new InvalidOperationException("Windows Credential Manager did not save the key.");
        }
        finally
        {
            Marshal.FreeHGlobal(blob);
        }
    }

    public string? Load(string name)
    {
        if (!CredRead(Target(name), Generic, 0, out var pointer) || pointer == IntPtr.Zero)
            return null;
        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(pointer);
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0)
                return "";
            var bytes = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public void Delete(string name) => CredDelete(Target(name), Generic, 0);

    public IReadOnlyList<string> Values()
    {
        var values = new List<string>();
        foreach (var name in ProviderCatalog.Names)
        {
            var value = Load(name);
            if (!string.IsNullOrEmpty(value))
                values.Add(value);
        }
        return values;
    }

    static string Target(string name) => "FlowAutomatico/" + name;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWrite(ref NativeCredential credential, uint flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    static extern void CredFree(IntPtr credential);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string UserName;
    }
}

public interface IProtector
{
    byte[] Protect(byte[] data);
    byte[] Unprotect(byte[] data);
}

public sealed class DpapiProtector : IProtector
{
    public byte[] Protect(byte[] data) => Crypt(data, true);
    public byte[] Unprotect(byte[] data) => Crypt(data, false);

    static byte[] Crypt(byte[] data, bool protect)
    {
        var input = new DataBlob();
        var output = new DataBlob();
        input.cbData = data.Length;
        input.pbData = Marshal.AllocHGlobal(data.Length);
        try
        {
            Marshal.Copy(data, 0, input.pbData, data.Length);
            var ok = protect
                ? CryptProtectData(ref input, "Flow Automatico", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, ref output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, ref output);
            if (!ok)
                throw new InvalidOperationException("Windows data protection failed.");
            var result = new byte[output.cbData];
            Marshal.Copy(output.pbData, result, 0, output.cbData);
            return result;
        }
        finally
        {
            if (input.pbData != IntPtr.Zero)
                Marshal.FreeHGlobal(input.pbData);
            if (output.pbData != IntPtr.Zero)
                LocalFree(output.pbData);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CryptProtectData(ref DataBlob dataIn, string description, IntPtr entropy, IntPtr reserved, IntPtr prompt, uint flags, ref DataBlob dataOut);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, uint flags, ref DataBlob dataOut);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr handle);
}

public sealed class IdentityProtector : IProtector
{
    public byte[] Protect(byte[] data) => data.ToArray();
    public byte[] Unprotect(byte[] data) => data.ToArray();
}

public interface ILicenseTransport
{
    Task<string> PostAsync(string url, string form, CancellationToken cancellationToken);
}

public sealed class HttpLicenseTransport : ILicenseTransport
{
    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(20) };

    public async Task<string> PostAsync(string url, string form, CancellationToken cancellationToken)
    {
        using var content = new StringContent(form, Encoding.UTF8, "application/x-www-form-urlencoded");
        using var response = await Client.PostAsync(url, content, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }
}

public sealed class LicenseRecord
{
    public string ProductId { get; set; } = "";
    public string SaleId { get; set; } = "";
    public string LicenseKey { get; set; } = "";
    public DateTimeOffset VerifiedAt { get; set; }
}

public sealed class LicenseRejectedException : Exception
{
    public LicenseRejectedException(string message) : base(message)
    {
    }
}

public sealed class LicenseStatus
{
    public bool Active { get; init; }
    public bool ConfirmedOnline { get; init; }
    public string Message { get; init; } = "";
}

public sealed class LicenseService
{
    readonly string _path;
    readonly IProtector _protector;
    readonly ILicenseTransport _transport;
    readonly string _productId;

    public LicenseService(string path, IProtector protector, ILicenseTransport transport, string? productId = null)
    {
        _path = path;
        _protector = protector;
        _transport = transport;
        _productId = productId ?? ProductInfo.GumroadProductId;
    }

    public LicenseRecord? Read()
    {
        if (!File.Exists(_path))
            return null;
        try
        {
            var plain = _protector.Unprotect(File.ReadAllBytes(_path));
            return JsonSerializer.Deserialize<LicenseRecord>(plain, JsonOptions.File);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
        {
            CrashLog.Fail("license check", ex);
            return null;
        }
    }

    public async Task<LicenseStatus> ActivateAsync(string licenseKey, CancellationToken cancellationToken)
    {
        var key = licenseKey.Trim();
        if (key.Length < 8)
            return new LicenseStatus { Message = "Enter the license key from your Gumroad receipt." };
        CrashLog.Remember(key);

        var form = "product_id=" + Uri.EscapeDataString(_productId)
            + "&license_key=" + Uri.EscapeDataString(key)
            + "&increment_uses_count=false";
        string body;
        try
        {
            body = await _transport.PostAsync("https://api.gumroad.com/v2/licenses/verify", form, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            CrashLog.Fail("license check", ex);
            var existing = Read();
            if (existing != null && existing.LicenseKey == key)
                return new LicenseStatus { Active = true, Message = "Couldn't confirm the license online. The saved license is still in use." };
            return new LicenseStatus { Message = "Flow Automatico could not reach Gumroad to check this receipt." };
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            CrashLog.Fail("license check", ex);
            return new LicenseStatus { Message = "Gumroad returned a response this app could not read." };
        }

        using (doc)
        {
            var root = doc.RootElement;
            var success = root.TryGetProperty("success", out var successElement) && successElement.ValueKind == JsonValueKind.True;
            if (!success)
                return new LicenseStatus { ConfirmedOnline = true, Message = "That license key was not accepted. Use the key on your Gumroad receipt." };
            if (!root.TryGetProperty("purchase", out var purchase))
                return new LicenseStatus { ConfirmedOnline = true, Message = "Gumroad did not return a purchase for this key." };
            if (Flag(purchase, "refunded"))
            {
                Delete();
                return new LicenseStatus { ConfirmedOnline = true, Message = "This purchase was refunded." };
            }
            if (Flag(purchase, "chargebacked"))
            {
                Delete();
                return new LicenseStatus { ConfirmedOnline = true, Message = "This purchase was charged back." };
            }

            var record = new LicenseRecord
            {
                ProductId = _productId,
                SaleId = purchase.TryGetProperty("sale_id", out var sale) ? sale.ToString().Trim('"') : "",
                LicenseKey = key,
                VerifiedAt = DateTimeOffset.Now
            };
            Write(record);
            return new LicenseStatus { Active = true, ConfirmedOnline = true, Message = "License active on this PC." };
        }
    }

    public async Task<LicenseStatus> CheckStartupAsync(CancellationToken cancellationToken)
    {
        var existing = Read();
        if (existing == null)
            return new LicenseStatus { Message = "Enter the license key from your Gumroad receipt." };
        return await ActivateAsync(existing.LicenseKey, cancellationToken).ConfigureAwait(false);
    }

    public void Delete()
    {
        if (File.Exists(_path))
            File.Delete(_path);
    }

    void Write(LicenseRecord record)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var plain = JsonSerializer.SerializeToUtf8Bytes(record, JsonOptions.File);
        File.WriteAllBytes(_path, _protector.Protect(plain));
    }

    static bool Flag(JsonElement purchase, string name) =>
        purchase.TryGetProperty(name, out var value) &&
        (value.ValueKind == JsonValueKind.True || (value.ValueKind == JsonValueKind.String && value.GetString() == "true"));
}
