using System.Security.Cryptography;
using FlowAutomatico;

if (args.Length > 0 && args[0] == "sign")
{
    using var signingKey = ECDsa.Create();
    signingKey.ImportFromPem(File.ReadAllText(args[1]));
    var payload = File.ReadAllBytes(args[2]);
    File.WriteAllBytes(args[3], signingKey.SignData(payload, HashAlgorithmName.SHA256));
    return;
}
var dir = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(".", ".secrets"));
Directory.CreateDirectory(dir);
var pemPath = Path.Combine(dir, "update-signing.pem");
using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
if (File.Exists(pemPath))
    ecdsa.ImportFromPem(File.ReadAllText(pemPath));
else
    File.WriteAllText(pemPath, ecdsa.ExportPkcs8PrivateKeyPem());
var pub = Path.Combine(dir, "update-signing.pub");
File.WriteAllText(pub, ecdsa.ExportSubjectPublicKeyInfoPem());
Console.WriteLine(ecdsa.ExportSubjectPublicKeyInfoPem());
if (args.Length > 1)
{
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
    IconFactory.Write(args[1], 16, 32, 48);
}
