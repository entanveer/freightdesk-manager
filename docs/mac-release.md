# Building and releasing the Mac app without a Mac

GitHub's hosted Macs build, sign, notarize, staple and test the package. Everything below is done from Windows.

The Mac app shares its protocol, scale, download and queue code with the Windows app. Only printing (CUPS), scale discovery, the window and the installer are its own: `src/FreightDesk.Manager.Mac` and `packaging/macos`.

## What the package installs

One `.pkg` serves every Mac on macOS 12 or later. It holds an Apple Silicon and an Intel build, and installs the one that fits.

| Path | What |
|---|---|
| `/Applications/FreightDesk Manager.app` | The app |
| `/Library/LaunchAgents/online.freightdesk.manager.agent.plist` | Keeps the background part on port 24444 running |
| `/Library/LaunchAgents/online.freightdesk.manager.window.plist` | Shows the menu bar icon at login |
| `~/Library/Application Support/FreightDesk/` | Settings, scale numbers and logs of each user |

The installer removes the 2023 Intel app, which uses the same port. **About, Uninstall…** removes everything except each user's settings and logs; without the window, run `sudo bash "/Applications/FreightDesk Manager.app/Contents/Resources/uninstall.sh"`.

## One-time Apple setup

Only the Apple Developer **Account Holder** can create Developer ID certificates.

1. On developer.apple.com, open Certificates, choose **+**, and create two certificates from the request files:

   | Certificate | Request file |
   |---|---|
   | Developer ID Application | `developer_id_application.csr` |
   | Developer ID Installer | `developer_id_installer.csr` |

   If Apple asks for an intermediary, choose **G2 Sub-CA**. Do not revoke the existing certificates.
2. In App Store Connect, open Users and Access, Integrations, and create a **team API key** for notarization. Download the `.p8` file (Apple allows this once), and note the Key ID and Issuer ID.

Combine each certificate with its private key into a password-protected `.p12`:

```bash
openssl x509 -inform DER -in developerID_application.cer -out application.pem
openssl pkcs12 -export -legacy -inkey developer_id_application.key -in application.pem -out application.p12
base64 -w0 application.p12 > application.p12.txt
```

Repeat for the installer certificate.

## GitHub secrets

Repository Settings, Secrets and variables, Actions:

| Secret | Value |
|---|---|
| `APPLICATION_P12_BASE64`, `APPLICATION_P12_PASSWORD` | Application `.p12` as base64, and its password |
| `INSTALLER_P12_BASE64`, `INSTALLER_P12_PASSWORD` | Installer `.p12` as base64, and its password |
| `APPLE_API_KEY_P8` | Full text of the `.p8` file |
| `APPLE_API_KEY_ID`, `APPLE_API_ISSUER` | Key ID and Issuer ID |

Never commit these files or paste them into a ticket.

## Making a release

1. In GitHub, open Actions, **FreightDesk Manager for Mac**, Run workflow. Enter the version and tick **Sign and notarize**.
2. Wait for the build and all four `smoke` jobs to pass. They install the package on Apple Silicon and Intel Macs, print to a captured printer, read a simulated scale, use the real window with clicks, shortcuts and menus, and uninstall. The `screenshots-*` files show the window on each Mac: `live-*` and `scale-*` are the running app, `pages/` is every page with sample data.
3. Download `mac-package`. It holds the `.pkg` and its SHA-256.

Leave the box unticked for a test build. Customers cannot open an unsigned package normally.

## What the cloud Macs cannot check

Real label printers and real scales. Before a wide release, test one 4x6 label, one Letter document and one scale on a real Mac.
