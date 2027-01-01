# Privacy Policy

**JustDownIt** is designed as a 100% local-first desktop application.

## 1. Zero Telemetry & Zero Accounts
- JustDownIt collects **no** analytics, usage telemetry, crash telemetry, advertising IDs, or personal data.
- No user account, cloud sign-in, or external backend server is required or contacted automatically.

## 2. Local Storage Only
- Download history, queues, category rules, and preferences are stored exclusively on your local machine (SQLite WAL database + portable JSON configuration in your install or `%AppData%\JustDownIt` folder).
- Sensitive credentials (proxy passwords, Debrid API keys) are protected locally using Windows DPAPI (`ProtectedData`).

## 3. Browser Extension Communication
- The optional Manifest V3 browser extension communicates exclusively with your local JustDownIt desktop process over an owner-restricted Windows Named Pipe (`JustDownItPipe`) and an origin-verified loopback fallback (`127.0.0.1:17891`).
- Captured cookies/headers are used solely to authenticate the download you initiated and are never transmitted to any third party. Temporary cookie files created for `yt-dlp` are overwritten and deleted immediately after the process exits.

## 4. Optional Network Features (User-Initiated / Opt-In Only)
1. **Direct Downloads / Media / Torrent:** Connects only to the URLs, peers, or hosts you explicitly request.
2. **GitHub Update Check (configurable in Settings):** Queries `api.github.com/repos/longtygu/JustDownIt/releases/latest` to check for newer versions.
3. **Media Tools Installer (user-triggered):** Downloads `yt-dlp` or `FFmpeg` directly from their official upstream releases when you click Download/Update.
4. **Debrid Integration (disabled by default):** Sends links only to the Debrid provider you explicitly enable with your own API key.
5. **LAN Remote Web UI / Aria2 JSON-RPC / HTTP MCP (disabled by default):** Listens only when explicitly enabled in Settings and requires a 256-bit API key.

## 5. Contact
Questions or privacy reports can be submitted through the official repository:
`https://github.com/longtygu/JustDownIt/issues`
