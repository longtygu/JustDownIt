<div align="center">
  <img src="src/JustDownIt.Desktop/Resources/AppIconSource.png" alt="JustDownIt Logo" width="96" height="96" />
  <h1>JustDownIt</h1>
  <p><strong>From Longtygu with Luv &lt;3</strong></p>
  <p><strong>The V2 of this app coming soon, using Rust !</strong></p>
  <p>
    Trình quản lý tải xuống tốc độ cực cao, tối ưu tài nguyên cho Windows 10/11<br />
    High-performance, resource-smart Windows 10/11 Download Manager
  </p>
  <p>
    <a href="https://github.com/longtygu/JustDownIt/releases/latest">
      <img src="https://img.shields.io/badge/Release-v0.4.1-16A34A?style=for-the-badge" alt="Release v0.4.1" />
    </a>
    <img src="https://img.shields.io/badge/.NET-8.0-512BD4?style=for-the-badge" alt=".NET 8.0" />
    <img src="https://img.shields.io/badge/License-Apache--2.0-2563EB?style=for-the-badge" alt="Apache-2.0 License" />
    <img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20(x64)-0078D4?style=for-the-badge" alt="Windows 10/11" />
    <img src="https://img.shields.io/badge/Package-Installer%20%7C%20Portable-0D9488?style=for-the-badge" alt="Installer or Portable" />
  </p>
  <p>
    <a href="#-tiếng-việt">🇻🇳 Tiếng Việt</a> •
    <a href="#-english">🇬🇧 English</a> •
    <a href="https://github.com/longtygu/JustDownIt/releases/latest">⬇️ Download v0.4.1</a>
  </p>
</div>

---

<div align="center">
  <img width="1218" height="764" alt="image" src="https://github.com/user-attachments/assets/53ec2605-cc65-42e8-86b3-86d6a31ea19f" />

  <br />
  <sub><em>Giao diện chính JustDownIt — Tải song song nhiều tệp 5 GB, biểu đồ thông lượng trực tiếp, chi tiết tệp tải & cụm 5 chế độ phát sáng.</em></sub>
</div>

---

## 🇻🇳 Tiếng Việt

**JustDownIt** là trình quản lý tải xuống (Download Manager) mã nguồn mở hiệu năng cao dành cho **Windows 10 (Build 19041+) và Windows 11**, được thiết kế với mục tiêu kép: **khai thác tối đa băng thông (> 100 MB/s)** trên các CDN tốc độ cao, đồng thời **vận hành thông minh, tiết kiệm tài nguyên và bền bỉ 24/7** trên cả máy văn phòng, laptop chạy pin lẫn máy treo tải hàng trăm tệp dài ngày.

### Mục lục
- [1. Tính năng nổi bật](#1-tính-năng-nổi-bật)
- [2. Cách vận hành](#2-cách-vận-hành)
- [3. Kiến trúc & Công nghệ đằng sau](#3-kiến-trúc--công-nghệ-đằng-sau)
- [4. Cài đặt & Sử dụng nhanh](#4-cài-đặt--sử-dụng-nhanh)
- [5. Hướng dẫn xử lý lỗi thường gặp (Troubleshooting)](#5-hướng-dẫn-xử-lý-lỗi-thường-gặp-troubleshooting)

---

### 1. Tính năng nổi bật

#### Động cơ tải đa luồng thích ứng (Adaptive Multi-Segment Engine)
- **Tối đa 48 kết nối song song đa IP:** Phân giải DNS đa IP xoay vòng (Round-Robin Multi-IP) kết hợp HTTP/1.1 song song và dự phòng tự động HTTP/2 & HTTP/3 (QUIC) giúp bão hòa đường truyền tốc độ cao (Google Drive, CDN, S3, GitHub...) vượt **100+ MB/s**.
- **ACK-Paced Slow-Start & Tự học trần kết nối theo máy chủ:** Tăng luồng êm từ `1 → 2 → 4 → 8 → 16 → 32 → 48` dựa trên phản hồi HTTP 206 thực tế. Tự nhận diện và khóa giới hạn kết nối với các host siết chặt (`limit_conn = 1 / 2 / 8` như **Fshare, 1fichier, Rapidgator**…), rút gọn luồng dư êm đẹp mà không gây bão retry hay `Failed`.
- **Ưu tiên tốc độ từng tệp (Lead-File Priority Boost) & Elastic Worker Pool:** Khi tải đồng thời nhiều tệp dung lượng lớn (ví dụ 5 tệp × 5 GB), động cơ dồn công suất tối đa cho tệp gần về đích nhất và **tự động mở rộng luồng cho tệp kế tiếp trong `< 400 ms`** ngay khi tệp trước hoàn tất.
- **Ghi đĩa Zero-Merge, Slow-Disk Backpressure & Trần RAM động:** Ghi trực tiếp đúng vị trí byte bằng `System.IO.RandomAccess`, cấp phát trước bằng **NTFS Sparse File**, gom ghi đệm đôi (**Ping-Pong Double-Buffering** `1–4 MB`) và tự hãm tốc độ kéo mạng theo trần RAM ghi đĩa (`16–1024 MB`) khi ghi vào HDD/USB/NAS chậm.
- **Xác thực 64-byte Resume Overlap & Vá đoạn lỗi cục bộ (Targeted Corrupt-Range Repair):** Tự động kéo lùi 64 byte đối chiếu với đĩa mỗi khi resume (phát hiện máy chủ đổi file âm thầm kể cả khi thiếu `ETag`/`If-Range`); cho phép tải bù đúng dải byte hỏng mà không phải tải lại cả tệp lớn.
- **Tăng tốc đa nguồn (Multi-Mirror `same_bytes`) & Tải lẻ tệp trong ZIP từ xa (Remote ZIP):** Hỗ trợ gán nhiều link mirror cho cùng một tác vụ (xác thực khớp byte đầu/giữa/cuối, tự tước `Cookie`/`Authorization`/`Referer` khác origin, tự loại mirror hỏng); hỗ trợ đọc mục lục **ZIP/ZIP64** qua HTTP `Range` để chọn tải lẻ từng tệp kèm kiểm tra CRC-32.
- **Tự giải quyết Host & Quy tắc theo tên miền (Per-Site Rules):** Tự vượt trang trung gian trên **Google Drive** (virus-scan confirm), **MediaFire**, **Gofile**, **Archive.org** và hỗ trợ bảng quy tắc bền vững theo tên miền (giới hạn luồng, thư mục, proxy, header, chế độ tuần tự).
- **Chế độ xem trước video HTTP tuần tự (Sequential Preview):** Tải tuần tự chunk đầu (4–16 MB) và phát trực tiếp tệp `.jdi.part` qua localhost loopback (`127.0.0.1` có token phiên) để xem trước bằng VLC/MPV ngay khi đang tải.

#### 5 chế độ vận hành linh hoạt (Hiệu ứng trượt mượt & phát sáng)
Chuyển nhanh ngay trên thanh trạng thái cửa sổ chính, cửa sổ Cài đặt hoặc **Taskbar Mini-Widget**:

| Chế độ | Luồng tối đa / tệp | Ghi đệm SSD | Cơ chế tối ưu | Phù hợp cho |
| --- | :---: | :---: | --- | --- |
| **Eco** *(Tiết kiệm)* | `6` | `4 MB` | Bật Windows **EcoQoS**, ưu tiên tiến trình thấp nhất | Chạy pin, họp online, vừa chơi game vừa tải |
| **Balance** *(Cân bằng)* | `24` | `2 MB` | Cân bằng giữa tốc độ cao và độ mượt toàn hệ thống | Sử dụng hằng ngày, lướt web, làm việc |
| **Turbo** *(Hiệu năng cao)* | `48` | `1 MB` | Bung tối đa kết nối đa IP & tốc độ phản hồi | Tải tệp lớn cần xong nhanh nhất |
| **Heavy 24/7** *(Treo tải nặng)* | `16` *(khóa 2 tệp/lượt)* | `4 MB` | Chống Sleep (`ES_SYSTEM_REQUIRED`), chờ rớt mạng 60 phút, tự dọn log & WAL checkpoint | Treo 100+ tệp liên tục nhiều ngày |
| **Auto** *(Tự động thích ứng)* | *Linh hoạt* | *Linh hoạt* | Tự dò trạng thái cửa sổ, nguồn điện AC/Pin và game/app toàn màn hình | Mặc định — "bật lên và quên đi" |

#### Giao diện Fluent hiện đại & Tiện ích trực quan
- **Thanh công cụ khoa học:** Nhóm điều khiển màu sắc trực quan (**Tiếp tục** xanh lá / **Tạm dừng** cam / **Dừng tất cả** đỏ), ô **Tìm kiếm** mở rộng linh hoạt ở giữa và cụm **Hàng đợi – Quy tắc – Cài đặt** gọn gàng ngoài cùng bên phải.
- **Phân đoạn động 2 chế độ:** Bấm vào từng hàng để mở khay phân đoạn, chuyển đổi 1 chạm giữa **Kiểu chi tiết** (từng ô phân đoạn + `%`) và **Kiểu rút gọn** (1 thanh ngang xanh lá chia đoạn trực quan) kèm nút dẹt thu gọn khay.
- **Khu vực giám sát trực tiếp & 5 phong cách biểu đồ (Speed Chart Styles):** Biểu đồ thông lượng độ tương phản cao với **5 kiểu hiển thị** (`Smooth Wave`, `Windows Task Manager 10×4`, `Bar Histogram`, `Minimal Line`, `CRT Oscilloscope`) áp dụng đồng bộ cho màn hình chính, trình trích xuất media, sóng cập nhật và **bảng giám sát tài nguyên 2×2 kiểu Task Manager** (CPU App/System, RAM, Disk I/O, Network) trong *Cài đặt → Nhật ký & Sửa lỗi*.
- **Theme & OS Skin Studio (31 Chủ đề + Phối màu Gradient theo vùng + Mẫu xem thử trực tiếp):** ComboBox chọn nhanh **15 giao diện OS** (**Apple Liquid Glass**, **Windows XP Luna Blue / Olive / Royale**, **Windows 7 Aero Glass**, **Windows 8 Metro `0px`**, **Windows 10 Fluent Classic**, **Windows 98 Classic 3D**, **macOS Aqua & Graphite**, **Kali Linux XFCE**, **GNOME Adwaita**, **KDE Breeze**, **Ubuntu Yaru**, **Windows 11 Fluent**) + **16 phong cách hiện đại & lập trình** (`Braun Tactile`, `Indigo Bento`, `Cyan Outline`, `Plum Sunset`, `Obsidian Cobalt`, `Orchid Slate`, `Nord`, `Dracula`, `Catppuccin`, `Tokyo Night`, `Gruvbox`, `Solarized`, `Cyberpunk`…), kèm **Gradient Color Studio** tùy biến chuyển sắc riêng cho từng vùng (Nền cửa sổ, Vùng Tab/Sidebar, Thanh tiêu đề, Thẻ nội dung) với 8 preset 1 chạm và góc `0°–360°`, hỗ trợ 7 ngôn ngữ (`VI/EN/RU/JA/KO/TH/DE`), tùy biến Hex và nhập **JSON / Base16 `.yaml` / pywal `colors.json`**.
- **Chuyển đổi định dạng & Nén mục tiêu 2-Pass (FFmpeg Converter & Shrink-to-Size):** Cửa sổ chuyển đổi riêng hỗ trợ cả đổi định dạng chi tiết lẫn **nén 2-Pass H.264 / CBR MP3 theo dung lượng mục tiêu** (`10 MB`, `16 MB`, `25 MB`, `50 MB` hoặc tùy chỉnh MB) kèm dự báo chất lượng trước khi nén.
- **Xem trước trực tiếp & Quét Windows Defender theo yêu cầu (`TaskDetails`):** Xem trước ảnh không khóa tệp, đoạn văn bản UTF-8 (`≤ 32 KB`), metadata media qua FFmpeg và nút quét nhanh 1 chạm bằng Windows Defender (`MpCmdRun.exe`).
- **Bộ tài liệu Pháp lý & Minh bạch (Apache-2.0):** Đi kèm đầy đủ `LICENSE`, `NOTICE`, `DISCLAIMER.md`, `PRIVACY.md`, `SECURITY.md`, `THIRD_PARTY_NOTICES.md`, hộp thoại xác nhận lần đầu và trình đọc ngay trong *Cài đặt → Giới thiệu*.

#### Tiện ích trình duyệt MV3 thông minh (Chrome, Edge, Brave, Cốc Cốc, Vivaldi, Opera, Firefox)
- **Tự dò & Cài đặt 1 chạm + Tự động cập nhật theo app:** Trong **Cài đặt → Trình duyệt & Web UI**, bấm **Tự dò & Cài đặt tự động** để quét trình duyệt, đăng ký NativeHost bằng **Extension ID cố định** (`lomdfpfjmjbepcoifmjbanlmkdojcgjh`) và tự đồng bộ mã nguồn Extension mỗi khi cập nhật phần mềm.
- **Nút tải video nổi ở góc trình phát (Floating Corner Overlay):** Tự động hiện nút tải gọn gàng ở góc mọi video trên YouTube, TikTok, Facebook, Vimeo, Bilibili, Twitch & HTML5 `<video>` (đóng gói trong Closed Shadow DOM, chọn nhanh `Best` / `1080p` / `720p` / `MP3` / `M4A` hoặc mở hộp thoại chọn chi tiết, đổi góc hiển thị tự do).
- **Phát hiện Video trực quan (Thumbnail 16:9 + Tên + Thời lượng) & Truyền Cookie sang `yt-dlp`:** Tự nhận diện cả luồng **HLS (`.m3u8`)** và **DASH (`.mpd`)**, truyền phiên cookie trình duyệt để tải video cần đăng nhập.
- **Kiểm soát linh hoạt & Tự gỡ lỗi:** Có nút gạt bật/tắt thủ công toàn tiện ích, nút **Không tự động quét link trang này**, **Không tự động tải ở trang này**, giữ `Alt`/`Ctrl` khi click để tải bằng trình duyệt gốc, và bảng **Chế độ tự gỡ lỗi (Self-Diagnostics)** tự động bật khi mất kết nối tới app.

#### Đa giao thức, Hệ sinh thái mở rộng (Debrid, Aria2 RPC, MCP) & Cập nhật GitHub
- **Đa giao thức:** HTTP/HTTPS, **FTP/FTPS** (`FluentFTP`), **SFTP** (`SSH.NET`), **Media/Video** (`yt-dlp` + `FFmpeg` có trình cập nhật tích hợp), **BitTorrent / Magnet** (`MonoTorrent` có **FastResume + DHT Cache**, **chọn tệp tải lẻ file-by-file** hỗ trợ tìm kiếm/lọc loại tệp, tải tuần tự và chỉnh sửa danh sách tệp đang tải).
- **Tự động hóa hậu kỳ & Phân loại thông minh:** Quy tắc phân loại chi tiết theo đuôi file / Wildcard / Regex tên tệp & tên miền (có bộ thử quy tắc trực tiếp & mẫu dựng sẵn), Hậu kỳ đa quy tắc tùy chỉnh (Auto Convert FFmpeg chuyển định dạng lưu bản sao/lưu đè, di chuyển theo đuôi, giải nén `.zip/.rar/.7z` an toàn chống Zip Slip/Zip Bomb, chạy script tùy chỉnh, quét Windows Defender CLI), Hàng đợi hẹn giờ (chạy giờ vàng, tắt máy/ngủ/ngủ đông có đếm ngược), và kiểm tra mã băm MD5/SHA-1/SHA-256/SHA-512.
- **Hệ sinh thái tùy chọn (mặc định tắt, bảo mật tối đa):**
  - **Web UI LAN + Aria2 JSON-RPC (`/jsonrpc`) + MCP Server (`/mcp`):** Điều khiển từ xa qua SignalR, tương thích extension/script Aria2 (`token:<apiKey>`), và giao tiếp trực tiếp với AI Agents qua Model Context Protocol (`X-Api-Key`).
  - **Debrid Providers:** Hỗ trợ **Real-Debrid**, **AllDebrid**, **Premiumize**, **TorBox** (API Key mã hóa cục bộ bằng Windows DPAPI).
  - **TLS/HTTP2 Impersonation Fallback (`curl-impersonate`):** Tùy chọn dự phòng BoringSSL khi host chặn HTTP `403`/`412` do TLS fingerprint (truyền cookie/header qua stdin, không vượt CAPTCHA).
- **Tự động cập nhật qua GitHub Releases:** Kiểm tra bản mới, xác thực SHA-256, tự chọn đúng gói **Inno Setup (`.exe`)** hoặc **Portable (`.zip`)**, bảo toàn 100% dữ liệu người dùng.

---

### 2. Cách vận hành

#### Luồng xử lý một tác vụ tải (Download Pipeline)
1. **Tiếp nhận & Phân loại:** Link từ Clipboard, hộp thoại thêm URL, tải hàng loạt, Drop Zone, Web UI hoặc Browser Extension đi qua `CategorizationService` để xác định thư mục đích và nhóm loại tệp.
2. **Thăm dò máy chủ (`ProbeAsync`):** Gửi `HEAD` (đóng socket ngay `Connection: close` để không chiếm suất trên host `limit_conn=1`) kèm dự phòng `GET Range: bytes=0-0` nhằm lấy dung lượng thực, `ETag`/`Last-Modified`, tên tệp chuẩn (`Content-Disposition`) và khả năng hỗ trợ `Accept-Ranges`.
3. **Chia phân đoạn & Co giãn động (`SegmentCoordinator`):**
   - Khởi tạo từ `1` luồng và nâng dần theo nhịp nhận dữ liệu thực (**ACK-Paced Slow-Start**).
   - Nếu máy chủ trả `503`/`429`/`403` do vượt giới hạn kết nối, động cơ ghi nhận trần kết nối cho tên miền đó trong 10 phút và trả các luồng dư về `Pending` một cách êm đẹp.
   - Khi một luồng hoàn thành phân đoạn của mình, thuật toán **Work-Stealing** tự động chia đôi phân đoạn còn lại lớn nhất để không bị "lết" ở 1% cuối.
4. **Ghi đĩa Zero-Merge & Checkpoint:** Dữ liệu ghi song song theo offset qua `ZeroMergeFileWriter` (`RandomAccess` + Double-Buffering) vào file `.jdi.part`, đồng thời lưu tiến độ định kỳ vào **SQLite WAL** để tắt đột ngột/mất điện vẫn nối tiếp nguyên vẹn.
5. **Hoàn tất & Hậu kỳ (`PostProcessor`):** Đổi tên sang tệp đích → xác thực Hash (nếu có) → quét Windows Defender (tùy chọn) → di chuyển sang thư mục đích (tùy chọn) → giải nén an toàn (tùy chọn).

#### Cơ chế giao tiếp Browser Extension ↔ Desktop
- Extension kết nối ưu tiên qua **Local Loopback Bridge** (`http://127.0.0.1:17891/ipc`, độ trễ `< 5 ms`, kiểm soát `Origin` chặt chẽ chỉ cho extension) và dự phòng qua **Native Messaging Host** (`JustDownIt.NativeHost.exe` ↔ Named Pipe bảo mật theo SID người dùng hiện tại).
- Nếu cả 2 kênh đều không phản hồi, Extension tự mở bảng **Self-Diagnostics** chẩn đoán chính xác nguyên nhân (app chưa mở, chưa đăng ký NativeHost, lệch Extension ID, tường lửa...) và đưa ra các bước khắc phục cụ thể.

#### Cơ chế lưu trữ thông minh (Portable-First + System Install Safe)
- Khi chạy từ thư mục **có quyền ghi** (bản Portable giải nén ở Desktop, ổ D, USB...): toàn bộ dữ liệu (`config.json`, `justdownit.db`, `logs/`, `bin/`, `torrent-cache/`, `extension/`) nằm **ngay cạnh `JustDownIt.exe`**.
- Khi cài đặt hệ thống vào thư mục **chỉ đọc** (như `C:\Program Files\JustDownIt`): `AppPaths` tự động phát hiện và chuyển toàn bộ dữ liệu người dùng sang **`%LOCALAPPDATA%\JustDownIt`**, đảm bảo chạy mượt không cần quyền Admin mỗi lần mở.

---

### 3. Kiến trúc & Công nghệ đằng sau

Dự án tổ chức theo **Clean Architecture + MVVM** tách biệt hoàn toàn giữa lõi tải (`Core`), lưu trữ (`Data`), giao diện (`Desktop`), giao tiếp trình duyệt (`NativeHost` + `BrowserExtension`) và điều khiển từ xa (`WebApi`):

```mermaid
flowchart LR
    subgraph EXT["Trình duyệt (MV3 Extension)"]
        BEXT["popup / background / content.js"]
    end

    subgraph IPC["Lớp giao tiếp cục bộ"]
        BRIDGE["Loopback HTTP Bridge (127.0.0.1:17891)"]
        NHOST["JustDownIt.NativeHost.exe (Named Pipe SID)"]
    end

    subgraph APP["JustDownIt Desktop (WPF + MVVM)"]
        UI["MainWindow · Settings · MiniWidget · DropZone"]
        VM["ViewModels (CommunityToolkit.Mvvm)"]
        ECO["EcoPowerService & WorkloadDetector (Win32)"]
    end

    subgraph CORE["JustDownIt.Core (Động cơ)"]
        ENG["DownloadEngine & SegmentCoordinator"]
        PROTO["HTTP/1.1-2-3 · FTP · SFTP · yt-dlp · MonoTorrent"]
        WRITER["ZeroMergeFileWriter (RandomAccess + NTFS Sparse)"]
        POST["PostProcessor & GitHubAppUpdater"]
    end

    subgraph DATA["Lưu trữ & Bảo mật"]
        DB["SQLite WAL + Dapper (justdownit.db)"]
        DPAPI["Windows DPAPI (SecretProtector)"]
    end

    subgraph WEB["JustDownIt.WebApi (Tùy chọn)"]
        KESTREL["ASP.NET Core Kestrel + SignalR + API Key"]
    end

    BEXT --> BRIDGE
    BEXT --> NHOST
    BRIDGE --> VM
    NHOST --> VM
    UI <--> VM
    ECO <--> ENG
    VM <--> ENG
    ENG --> PROTO
    PROTO --> WRITER
    ENG --> POST
    ENG <--> DB
    DB --- DPAPI
    KESTREL <--> ENG
```

#### Ngăn xếp công nghệ (Tech Stack)

| Lớp | Công nghệ & Thư viện | Vai trò |
| --- | --- | --- |
| **Runtime & Ngôn ngữ** | `.NET 8.0` (`C# 12`), Windows 10 `19041+` / Windows 11 (`x64`) | Hiệu năng cao, `SocketsHttpHandler`, `RandomAccess`, tự đóng gói độc lập |
| **Giao diện Desktop** | `WPF` + `WPF-UI 4.3.0` + `WPF-UI.Tray` + `CommunityToolkit.Mvvm 8.4.2` | Giao diện Fluent hiện đại, Mica/Acrylic/Blur, MVVM sạch không chặn luồng UI |
| **Cơ sở dữ liệu** | `Microsoft.Data.Sqlite 8.0` (chế độ **WAL**) + `Dapper 2.1` | Lưu checkpoint phân đoạn & lịch sử chống hỏng DB khi mất điện, truy vấn siêu nhẹ |
| **Giao thức mạng** | `SocketsHttpHandler` (HTTP/1.1-2-3), `FluentFTP 52.1`, `SSH.NET 2026.0.1` | Tải đa luồng HTTP/HTTPS, FTP/FTPS, SFTP |
| **Media & Torrent** | `yt-dlp` + `FFmpeg` (tự cập nhật), `MonoTorrent 3.0.2` | Bắt & ghép video 4K/HLS/DASH kèm cookie; tải BitTorrent/Magnet có FastResume |
| **Hậu kỳ & Nén** | `SharpCompress 1.0`, Windows Defender `MpCmdRun.exe` | Giải nén `.zip/.rar/.7z` chống Zip Slip/Zip Bomb, quét virus tự động |
| **Bảo mật & Log** | `Windows DPAPI (ProtectedData)`, `Serilog 4.4` (Rolling Daily Logs) | Mã hóa cookie/proxy/mật khẩu tại chỗ theo tài khoản Windows, ghi log gọn nhẹ |
| **Remote Web UI, Aria2 & MCP** | `ASP.NET Core Kestrel` + `SignalR` + `/jsonrpc` + `/mcp` | Điều khiển từ xa qua LAN, tương thích Aria2 JSON-RPC và MCP Server cho AI Agents |
| **Đóng gói & Kiểm thử** | **Inno Setup 6** (`LZMA2 Ultra64` solid), **xUnit** (`200/200` automated tests) | Bộ cài nhẹ (kèm trang Apache-2.0 & Thông báo pháp lý), kiểm thử tự động Core, Chaos Lab, Fuzz parsers, OS Theme & Gradient Studio, Telemetry, Shrink-to-Size, IPC, UI STA & Updater |

---

### 4. Cài đặt & Sử dụng nhanh

Chọn 1 trong 2 gói tại [**GitHub Releases**](https://github.com/longtygu/JustDownIt/releases/latest) *(cả 2 đều tích hợp sẵn .NET 8 Runtime, không cần cài thêm thành phần phụ)*:

- **Bản cài đặt nhẹ (Khuyên dùng):** Tải **`JustDownIt-0.4.1-win-x64-setup.exe`** (`~87 MB`, nén `LZMA2 Ultra` bằng Inno Setup 6) → chạy cài đặt nhanh, tự tạo shortcut Desktop/Start Menu, hỗ trợ cài cho riêng user (không cần Admin) hoặc toàn máy (`Program Files`).
- **Bản Portable:** Tải **`JustDownIt-0.4.1-win-x64-portable.zip`** (`~122 MB`) → giải nén vào thư mục bất kỳ → chạy **`JustDownIt.exe`**.
- **Cài Tiện ích trình duyệt (1 chạm):**
  1. Mở **JustDownIt → Cài đặt → Trình duyệt & Web UI → Tự dò & Cài đặt tự động**.
  2. Nếu trình duyệt chưa cài Extension lần đầu, app sẽ mở sẵn trang quản lý Extension và thư mục `extension/` → bật **Developer mode** → bấm **Load unpacked** → chọn thư mục `extension/`.
  3. Từ các lần cập nhật sau, Extension tự đồng bộ mã nguồn theo app với ID cố định `lomdfpfjmjbepcoifmjbanlmkdojcgjh`.

#### Cấu trúc thư mục dữ liệu

```text
JustDownIt/ (Portable)  hoặc  %LOCALAPPDATA%\JustDownIt\ (khi cài vào Program Files)
├── config.json              # Thiết lập người dùng (được bảo toàn khi cập nhật)
├── justdownit.db            # Cơ sở dữ liệu SQLite WAL lưu tác vụ & phân đoạn
├── logs/                    # Nhật ký hoạt động Serilog (tự xoay vòng 7 ngày)
├── bin/                     # Công cụ yt-dlp.exe & ffmpeg.exe (tải trong Cài đặt)
├── torrent-cache/           # Dữ liệu FastResume & DHT Cache cho Torrent
└── extension/               # Mã nguồn tiện ích trình duyệt MV3 đã đồng bộ
```

---

### 5. Hướng dẫn xử lý lỗi thường gặp (Troubleshooting)

<details>
<summary><strong>1. Tiện ích trình duyệt báo "Chưa kết nối" hoặc không bắt được link</strong></summary>

1. Đảm bảo phần mềm **JustDownIt** đang chạy (kiểm tra biểu tượng ở khay hệ thống / System Tray).
2. Bấm vào biểu tượng Extension → bảng **Chế độ tự gỡ lỗi (Self-Diagnostics)** sẽ tự hiện trạng thái của cả 2 kênh:
   - `Local Bridge (127.0.0.1:17891)`: nếu báo `Connection refused` hoặc `Timeout`, hãy mở lại JustDownIt và kiểm tra tường lửa/Antivirus không chặn kết nối loopback `127.0.0.1:17891`.
   - `Native Messaging Host`: nếu báo `not found` hoặc `forbidden`, hãy vào **JustDownIt → Cài đặt → Trình duyệt & Web UI → Tự dò & Cài đặt tự động** để đăng ký lại NativeHost.
3. Nếu vừa cập nhật bản JustDownIt mới, vào `chrome://extensions` (hoặc `edge://extensions`) và bấm biểu tượng **↻ (Tải lại)** trên thẻ **JustDownIt Browser Integration**.
4. Kiểm tra trong popup Extension xem bạn có đang tắt công tắc tổng ở góc trên phải hoặc bật **Không tự động tải ở trang này** / **Không tự động quét link trang này** hay không.

</details>

<details>
<summary><strong>2. Tải từ Fshare / 1fichier / Google Drive bị chậm hoặc báo lỗi 403 / 410 / 503</strong></summary>

- **Lỗi `503` hoặc rớt luồng trên Fshare / host giới hạn kết nối:** JustDownIt v0.1.0 đã có cơ chế tự học trần kết nối (`limit_conn`) và khởi động êm từ 1 luồng. Nếu bạn đang tải nhiều tệp cùng lúc từ cùng 1 host, hãy tạm dừng bớt để tải **1 tệp/lượt** (hoặc chuyển sang chế độ **Heavy 24/7**).
- **Lỗi `403 Forbidden` / `410 Gone` sau khi tạm dừng lâu:** Các dịch vụ như Fshare, Google Drive, OneDrive thường cấp link tải có thời hạn (hết hạn sau vài giờ). Hãy chuột phải vào tác vụ → **Làm mới địa chỉ tải (Refresh Address)** → dán link tải mới lấy lại từ trình duyệt để tiếp tục đúng phần trăm đang dở mà **không cần tải lại từ 0%**.

</details>

<details>
<summary><strong>3. Bấm tải Video (YouTube / TikTok / Facebook / HLS) báo thiếu yt-dlp hoặc lỗi đăng nhập</strong></summary>

1. Vào **Cài đặt → Tải về → Công cụ Media (yt-dlp & FFmpeg)** và bấm **Cập nhật yt-dlp** và **Cập nhật FFmpeg** để app tự tải công cụ mới nhất về thư mục `bin/`.
2. Với video cần đăng nhập / giới hạn độ tuổi / thành viên: hãy mở trang video trên trình duyệt đã đăng nhập rồi bấm **Tải về** trực tiếp trên **thẻ video trong popup Extension** — Extension sẽ tự gửi kèm Cookie phiên đăng nhập sang `yt-dlp`.

</details>

<details>
<summary><strong>4. Windows SmartScreen hoặc Antivirus hiện cảnh báo khi cài đặt / cập nhật</strong></summary>

- Do ứng dụng mã nguồn mở chưa mua chứng chỉ ký số thương mại (Code Signing Certificate), Windows SmartScreen có thể hiện thông báo *"Windows protected your PC"*.
- Bạn có thể tự đối chiếu mã toàn vẹn **SHA-256** với tệp `SHA256SUMS.txt` trên GitHub Releases bằng PowerShell:
  ```powershell
  Get-FileHash .\JustDownIt-0.4.1-win-x64-setup.exe -Algorithm SHA256
  ```
- Sau khi xác nhận khớp mã băm, bấm **More info → Run anyway** để cài đặt bình thường.

</details>

<details>
<summary><strong>5. Không mở được Remote Web UI qua mạng LAN (cổng 17890)</strong></summary>

- Tính năng Web UI **tắt mặc định** để bảo mật. Bật tại **Cài đặt → Trình duyệt & Web UI → Bật Web API từ xa**, lưu lại và sao chép **API Key**.
- Nếu cổng `17890` bị ứng dụng khác chiếm, đổi sang cổng khác (ví dụ `17895`) trong Cài đặt — app sẽ vẫn khởi động bình thường mà không bị treo.
- Nếu truy cập từ điện thoại/máy khác cùng Wi-Fi không được, hãy kiểm tra Windows Firewall đã mở cổng tương ứng cho mạng Private (LAN) chưa.
- Lưu ý: Nhập sai API Key quá **20 lần/phút** từ cùng một IP sẽ bị tạm chặn (`HTTP 429`) trong 1 phút.

</details>

<details>
<summary><strong>6. Cách kiểm tra nhật ký lỗi (Logs) và gửi báo lỗi</strong></summary>

- **Bản Portable:** mở thư mục `logs\justdownit-YYYYMMDD.log` cạnh `JustDownIt.exe`.
- **Bản cài vào `Program Files`:** nhấn `Win + R` → nhập `%LOCALAPPDATA%\JustDownIt\logs` → Enter.
- Khi tạo [GitHub Issue](https://github.com/longtygu/JustDownIt/issues), vui lòng đính kèm phiên bản JustDownIt, hệ điều hành (Win 10/11) và đoạn cuối file log *(xóa các link/cookie riêng tư nếu có)*.

</details>

---

## 🇬🇧 English

**JustDownIt** is an open-source, high-performance, resource-smart download manager for **Windows 10 (Build 19041+) and Windows 11**. Engineered with `.NET 8.0`, `WPF` (`WPF-UI`), and crash-safe `SQLite WAL` persistence, it saturates fast CDNs beyond **100+ MB/s** while adapting gracefully to strict `limit_conn` hosts, laptop battery constraints, and unattended multi-day download queues.

### Key Capabilities

- **Adaptive Multi-Segment Engine (Up to 48 Multi-IP Parallel Connections):**
  - **Multi-IP Round-Robin DNS + Parallel HTTP/1.1 (with automatic HTTP/2 & HTTP/3 QUIC fallback):** Saturates high-bandwidth servers (Google Drive, CDNs, S3, GitHub) past **100+ MB/s**.
  - **ACK-Paced Slow-Start & Per-Host Concurrency Learning:** Gently scales `1 → 2 → 4 → 8 → 16 → 32 → 48` based on real HTTP 206 ACKs. Automatically learns strict host caps (e.g., Fshare, 1fichier, Rapidgator) and cleanly yields excess workers back to `Pending` — zero retry storms, zero spurious failures.
  - **Lead-File Priority Boost & Elastic Worker Pool:** Focuses peak concurrency on the file closest to completion and **dynamically boosts the next active file within `< 400 ms`** as soon as the lead finishes.
  - **Zero-Merge Disk I/O:** `System.IO.RandomAccess` + Windows NTFS Sparse pre-allocation + ping-pong double-buffered async writes (`1–4 MB`) eliminate post-download merge pauses and reduce SSD write amplification.
- **5 Smooth-Sliding Operating Modes (Desktop + Taskbar Mini-Widget):**
  - **Eco:** Windows `EcoQoS` efficiency priority, up to 6 sockets, `4 MB` coalesced SSD writes.
  - **Balance:** Up to 24 sockets/file — fast transfers while keeping daily work responsive.
  - **Turbo:** Full performance up to 48 parallel multi-IP sockets.
  - **Heavy 24/7:** Purpose-built for 100+ files over 5+ days — strict 2-file concurrency, steady 16 sockets, Win32 anti-Sleep (`ES_SYSTEM_REQUIRED`), 60-minute network outage recovery, deferred retry, and automatic SQLite log pruning & WAL checkpointing.
  - **Auto:** Real-time workload adaptation — drops to **Eco** when minimized, on battery, or during fullscreen games/heavy apps; uses **Balance** for casual browsing/small files; accelerates to **Turbo** on idle AC large downloads.
- **Fluent UI, Dynamic Segments & Smart MV3 Browser Extension:**
  - Expanding center **Search Bar**, far-right **Queues – Rules – Settings** cluster, color-coded **Start / Pause / Stop All** buttons, expandable **Dynamic Segments** (switching between Detailed Segment Cards and Compact Unified Green Bar), live **Throughput Graph**, **Download File Details** with one-click **Copy Link**, Dark/Light/System themes, Mica/Acrylic/Blur, Taskbar Mini-Widget with quick mode switcher, Floating Drop Zone, and bilingual **EN/VI** UI.
  - **One-Click Browser Auto-Installer & MV3 Extension:** Auto-detects Chrome, Edge, Brave, Cốc Cốc, Vivaldi, Opera, and Firefox; registers NativeHost using a deterministic Extension ID (`lomdfpfjmjbepcoifmjbanlmkdojcgjh`); auto-syncs extension updates with app updates; shows **16:9 video thumbnails + titles + duration**; routes video/HLS/DASH cards straight to **`yt-dlp` with browser cookies**; includes master toggle, per-site no-scan / no-auto-download toggles, and automatic **Self-Diagnostics**.
- **Multi-Protocol, Post-Processing, LAN Web UI & GitHub Auto-Updater:**
  - Supports **HTTP/HTTPS**, **FTP/FTPS** (`FluentFTP`), **SFTP** (`SSH.NET`), **Media/Video** (`yt-dlp` + `FFmpeg` with built-in updater), and **BitTorrent / Magnet** (`MonoTorrent` with **FastResume + DHT Cache**).
  - Scheduled queues, auto-categorization, Windows Defender CLI scan, async cross-volume auto-move, Zip-Slip & Zip-Bomb protected extraction (`.zip/.rar/.7z`), DPAPI credential encryption at rest, opt-in API-key-protected **LAN Web UI** (SignalR + auth rate-limiting), and one-click **GitHub Releases Auto-Updater** with SHA-256 verification.

### Quick Start

Choose either self-contained package from [**GitHub Releases**](https://github.com/longtygu/JustDownIt/releases/latest) *(no external `.NET` runtime required)*:

- **Lightweight Installer (Recommended):** Download **`JustDownIt-0.4.1-win-x64-setup.exe`** (`~87 MB`, LZMA2 Ultra via Inno Setup 6) for one-click installation with Desktop/Start Menu shortcuts and per-user or system-wide (`Program Files`) support.
- **Portable ZIP:** Download **`JustDownIt-0.4.1-win-x64-portable.zip`** (`~122 MB`), extract anywhere, and launch **`JustDownIt.exe`**.
- **Browser Extension:** Open **Settings → Browser & Web UI → Auto-Detect & Install**.

### Common Troubleshooting

| Issue | Resolution |
| --- | --- |
| **Extension shows "Disconnected"** | Ensure JustDownIt is running, inspect the built-in **Self-Diagnostics** card in the popup, and click **Auto-Detect & Install** in *Settings → Browser & Web UI*. After app updates, click **↻ Reload** on `chrome://extensions`. |
| **Expired download link (`403` / `410`)** | Right-click the paused/failed task → **Refresh Address** and paste a fresh download URL to resume from the exact checkpoint without restarting from 0%. |
| **Video download fails or requires login** | Update `yt-dlp` & `FFmpeg` in *Settings → Downloads → Media Tools*, then click **Download** directly from the **Extension video card** so browser session cookies are passed securely. |
| **Where are data & logs stored?** | Next to `JustDownIt.exe` in Portable mode, or automatically under `%LOCALAPPDATA%\JustDownIt\` when installed into read-only `C:\Program Files\JustDownIt\`. |
| **Windows SmartScreen warning** | Verify the package hash against `SHA256SUMS.txt` on the Release page (`Get-FileHash <file> -Algorithm SHA256`), then choose *More info → Run anyway*. |

### Build & Package from Source

```powershell
# Build & run all 200 automated tests (Debug / Release)
dotnet build JustDownIt.sln -c Release
dotnet test JustDownIt.sln -c Release --no-build

# Build lightweight Inno Setup 6 installer (requires ISCC.exe)
ISCC.exe /DAppVersion=0.4.1 /DSourceDir=artifacts\publish\win-x64 /DOutputDir=artifacts\release installer\JustDownIt.iss
```

---

<div align="center">
  <sub>Made with ❤️ by <a href="https://github.com/longtygu">Longtygu</a></sub>
</div>
