# Security Policy

## Supported Versions
Only the latest release of **JustDownIt** receives security fixes.

## Reporting a Vulnerability
Please report security vulnerabilities **privately** using GitHub Security Advisories instead of opening a public issue:
- `https://github.com/longtygu/JustDownIt/security/advisories/new`

Please include:
- Windows version, architecture, and JustDownIt version
- Affected project/component (`JustDownIt.Core`, `JustDownIt.Data`, `JustDownIt.WebApi`, `JustDownIt.NativeHost`, `JustDownIt.Desktop`, or `JustDownIt.BrowserExtension`)
- Steps to reproduce or proof-of-concept and impact assessment

## Security Hardening Architecture
- Owner-SID restricted Windows Named Pipe (`JustDownItPipe`) and strict `Host` + `Origin` + scheme validation on loopback bridge (`127.0.0.1:17891`).
- Constant-time API key verification, request body ceiling, security headers, and per-IP failure rate limiting on opt-in LAN Web UI, Aria2 JSON-RPC, and HTTP MCP.
- Zip-Slip path-traversal guards, Zip-Bomb size ceilings, SSRF private-IP guards, shell command metacharacter sanitization, loopback preview MIME sanitization, and secure overwrite-then-delete cleanup for temporary cookie jars.
- SHA-256 verification for application updates and optional Windows Defender (`MpCmdRun.exe`) post-download and on-demand malware scanning.

## Verifying Official Releases
Every official GitHub Release includes a **`SHA256SUMS.txt`** checksum manifest. Verify downloaded files before running:

```powershell
Get-FileHash .\JustDownIt-0.4.0-win-x64-setup.exe -Algorithm SHA256
```
Compare the output against the corresponding entry in `SHA256SUMS.txt`.
