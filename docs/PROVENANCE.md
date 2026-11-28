# Provenance register

Product: Flow Automatico 1.0.0, win-x64.
Owner: KC Labs.
Date: 2026-11-27.

This register lists the origin of what ships. It is not a legal opinion.

## Name

The design specification used the name FlowForge. A search on 2026-11-27 found that name already used by FlowForgeSoft, LLC for desktop software, and previously by the company that became FlowFuse. The owner chose the public name Flow Automatico. A search the same day did not find a product under that exact name. That search is a record, not a trademark clearance.

## Owner decisions that differ from a design sentence

- Storage is an original atomic document store with schema migrations. The design named SQLite. The owner declined third-party database code on 2026-11-27. The records are still Workflow, Node, Edge, Run, and ActionLog.
- The interface uses Segoe UI and Consolas, which are Windows fonts and are not copied into the installer. The design named Lato. The owner declined bundling that font on 2026-11-27.
- Updates install from a signed manifest on the public GitHub repository KCarino18/Flow-Automatico. The owner chose this on 2026-11-27. The installer can be downloaded without paying. A Gumroad receipt license is required to run the app. The Gumroad listing stays an unpublished draft.
- The private manifest key was generated in `.secrets/update-signing.pem`. That folder is gitignored and is not copied into Setup.exe. The public key is pinned in ProductInfo. There is no Authenticode certificate, so Windows SmartScreen may warn. The installer does not ask anyone to turn security off.

## Runtime and platform APIs

| Item | Origin | Terms | Approval |
| --- | --- | --- | --- |
| .NET 10 LTS and the Windows Desktop WPF runtime | Microsoft, redistributed in the self-contained build | Microsoft .NET runtime license | Owner, as the design's named platform |
| Windows Credential Manager, DPAPI, Task Scheduler, WScript.Shell shortcuts | Windows APIs called from original code | Windows SDK / OS terms | Owner, as official platform APIs |
| ECDSA P-256, SHA-256, HTTPS, JSON, zip | .NET base libraries | Included with the runtime | Same platform approval |
| Segoe UI, Consolas | Installed with Windows, not bundled | Windows font terms | Owner exception to Lato |

No NuGet packages, no third-party source, and no bundled fonts or images from other products are in this release.

## Original files

Application source, the geometric mark, the icon, the cover art, the PDF guide, the installer behavior, and this register were written for KC Labs in this repository. Design intent came from the owner's FlowForge design specification and the KC Labs engineering standard, both kept beside the source.

## Update channel

Manifest URL: https://raw.githubusercontent.com/KCarino18/Flow-Automatico/main/updates/win-x64/manifest.json
Package host: GitHub Releases for KCarino18/Flow-Automatico.
The manifest is signed. The package hash is inside the signed manifest. A failed check leaves the installed build in place.

## Release gaps

Authenticode signing is not available for this build. Gumroad license-key generation has to be switched on in the product editor; the store API used to create the draft cannot flip that switch. Until it is on, receipt verification cannot succeed.
