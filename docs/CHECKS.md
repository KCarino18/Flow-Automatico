# Flow Automatico checks

Run the automated suite first. Then walk the manual steps on this PC. A failure writes a crash file under `%LocalAppData%\Flow Automatico\data\crashes\`. The session breadcrumb is `crashes\session.log`. A crash file is named `crashes\crash-yyyyMMdd-HHmmss.json`.

Each crash file records when it happened (UTC, version `1.0.1`, and the process role), where it happened (operation, workflow, run, node, and the stack with file and line), how it happened (exception type, redacted message, inner exceptions, and the last 40 steps), and why (`network`, `disk`, `path`, `approval`, `license`, `update`, `provider`, or `unhandled`). API keys, license keys, and `sk-` values are replaced with `[redacted]`. Nothing in these files is sent off the PC.

## Automated

```
dotnet run --project src/FlowAutomatico.Tests -c Release
```

Require the last line to be `ALL PASSED`.

- Cycles are rejected.
- `..`, UNC, and alternate-stream paths are rejected.
- A dry-run writes nothing and creates no backup.
- A forged approval source cannot delete. A review-screen approval can, and undo restores the file.
- Network loss keeps finished steps, and resume completes.
- Cancel does not write the later file.
- A disk-full write fails the run and says why.
- A Unicode path and a 2 MB file round-trip.
- A compare follows only the true branch.
- Two triggers do not overlap.
- A version-0 store migrates and keeps the workflow.
- Exports and the diagnostic log redact secrets.
- Provider 401 is not retried, 429 is retried, malformed JSON fails, and a budget of 0 sends nothing.
- License activation, refund removal, and offline reuse of a saved license.
- DPAPI and Credential Manager round-trip.
- Update cases: the current build changes nothing; offline, bad signature, corrupt manifest, interrupted download, wrong platform, older version, and bad hash are rejected; a failed launch rolls back; a newer install succeeds.
- Uninstall removes program files and leaves data and the license.
- Trigger registration is recorded, and a folder trigger ignores paths outside the allowed folder.
- The pinned public key matches the private key in `.secrets`.
- A thrown exception that contains a fake secret produces one crash file. The file contains the stack, the operation `write file`, the cause `disk`, and `[redacted]`. It does not contain the secret. `session.log` names the earlier `license check` step.

The crash file from that last check is in the test's temporary data folder, not in LocalAppData.

## Manual

Do these after the suite passes, using a 1.0.1 build. If a step fails, open the newest file in `%LocalAppData%\Flow Automatico\data\crashes\` and read the operation, cause, stack, and breadcrumbs.

- Run `publish\Setup.exe` from a normal account. Confirm `%LocalAppData%\Flow Automatico\app\FlowAutomatico.exe`, the Start menu shortcuts, and that Windows did not ask for an administrator. `session.log` names the `install` step. A hash mismatch or a failed copy leaves a crash file for `install`.
- Start the installed app. A 1.0.1 copy stays on 1.0.1 when the manifest is current. An older 1.0.0 copy installs the signed 1.0.1 package. A failed check leaves a crash file for `update check` and keeps the installed files.
- Leave the license key empty. The window stays on activation. Enter a bad key. The window stays, and the crash file cause is `license`. A real receipt works only after Gumroad license keys are turned on in the product editor.
- Create a workflow, add one allowed folder, dry-run a write, then run it. The dry-run leaves the file unchanged. `session.log` names `dry-run` and `file action`. A delete waits until Review is approved. Undo restores the file.
- Save an API key in Settings. Export the workflow and confirm the key is absent. `session.log` and any crash file do not contain the key.
- Describe a task against Ollama or LM Studio only if one is running. If it is not, the window shows a provider error and the crash file cause is `provider` or `network`.
- Save a daily schedule and a folder trigger. Confirm the per-user Task Scheduler entries. Drop a file in the folder and see a run that stops at approval. `session.log` names `worker start`.
- Run Uninstall. Program files and shortcuts are gone. The data folder and license file remain. `session.log` names `uninstall`.
- Open `Flow-Automatico-ReadMe.pdf` and both covers from the [v1.0.1 release](https://github.com/KCarino18/Flow-Automatico/releases/tag/v1.0.1). The Gumroad draft at https://kclabs.gumroad.com/l/flow-automatico stays unpublished and lists Setup.exe and the PDF.

Do not publish the Gumroad product. Do not commit the private update key.
