# Decisions: HentaiPark 双端（Windows + iOS）架构修复与适配

## 2026-11-28 架构修复与交付闭环

### 1. Windows 端（WinUI 3 / C#）启动死锁与解密修复
- **问题 1（resources.pri 缺失）**：原项目在未打包模式下运行报错 `0xc000027b`（PRI 资源找不到），系 csproj 缺少非打包资源生成开关。
  - **决策**：在 `Park.Windows.csproj` 中补齐 `<EnableMsixTooling>true</EnableMsixTooling>`，确保 build 时自动生成 `resources.pri` 并放置在输出根目录。
- **问题 2（关闭进程死锁）**：主窗口关闭时后台异步网络/播放任务未能及时 cancel，导致进程假死驻留后台。
  - **决策**：在 `OnAppWindowClosing` 中设置 2 秒优雅退出超时，超时兜底执行 `Environment.Exit(0)` 彻底释放。
- **问题 3（短剧封面无图）**：短剧站点（如黄果、天天等）采用 AES-CBC 对封面图片进行了防盗链加密，原生 Image 控件无法直接渲染。
  - **决策**：在 `SourceManager.cs` 中根据源声明的 `imageHeaders` 与 `imageDecrypt` 属性，走内存解密流水线，动态交付解密后的图片流。
- **产物归档**：Windows 免安装绿色版部署至 `D:\fly\HentaiPark\HentaiPark.exe`。

---

### 2. iOS 端（Flutter / arm64）Fake-IP 代理与 SSRF 阻断彻底根除
- **问题**：在 iPhone 6s Plus (iOS 15.8.7 / Dopamine 越狱) 搭配小火箭（Shadowrocket TUN 模式）下播放短剧或 AI 黄果漫剧，频繁报错：“`加载失败 媒体主机解析到了内网或保留地址，已拒绝连接`”。
- **根因**：
  1. `lib/engine/network_client.dart` 与 `lib/engine/public_media_address.dart` 包含过激的 SSRF 本地防护；
  2. 小火箭接管流量时将部分域名映射为 Fake-IP（`198.18.0.0/15`）或系统 VPN 虚拟网卡保留地址；
  3. `publicMediaAddresses(host)` 中写死：只要解析结果包含非公网 IP 或未完全命中规则，立即抛出 `throw SourceError('CONFIG', '媒体主机解析到了内网或保留地址，已拒绝连接')`，导致直连与播放器连接在建立前被 App 内部误杀。
- **决策**：
  1. 彻底移除 `throw SourceError` 的强阻断逻辑；
  2. 重构 `publicMediaAddresses`：优先过滤返回可用的公网 IP；若全部为特殊/保留/Fake-IP，不再主动报错，直接返回解析地址，把连接权交还给 iOS 系统底层 Socket 和 VPN 隧道自行握手；
  3. 开放 `.github/workflows/ios.yml` 的 `workflow_dispatch`，利用云端 macOS Runner 自动构建生成 unsigned arm64 IPA。
- **产物归档**：
  - 代码提交：`c06130a` 推送至权威 Fork 库 `willame/Hentai-Park`；
  - iOS 产物：`D:\fly\HentaiPark\ios\HentaiPark-0.15.4-85-ios-arm64-unsigned.ipa`；
  - 实机验证：用户在 6sp 覆盖安装后，短剧及“AI 黄果漫剧”端到端播放完全正常。

---

### 3. 站点插件架构盘点与目标站接入可行性评估（2026-11-28 / 2026-12-07 落盘）
- **插件架构**：微内核与解析源解耦，客户端通过 `assets/runtime/park_runtime.js` 提供统一的网络/DOM/加密运行时，`assets/sources/*.js` 共计内置 **101 个独立站点插件**，覆盖短视频（7）、AI 漫剧/短剧（4）、成人视频（10）、JAV（11）、同人漫画（7）、动漫（5）、ASMR（7）、直播/录播（8）、小说（7）、插画 Booru（8）、以图搜番（6）、Galgame/网游（7）等 12 大类。
- **目标站可行性评估结论**：
  1. `https://ezvizpj.com/`（萤石云破解站）：**【极高 / 完全可行】**。典型 PHP + Vue/Bootstrap 站点，无 Cloudflare 强盾，详情页 `/videos/<id>/` 采用 `dplayer-hls.js`，实测带 `Referer: https://ezvizpj.com/` 可直接拉取 `op.orwebn.cn` 下标准 m3u8 播放列表与 AES-128 切片（`crypt.key` + `.ts`）。与 `jable.js` / `missav.js` 高度同构，后续若接入只需在 `assets/sources/` 新增约 80 行规则脚本（本轮暂不开发，待用户指示后再动）。
  2. `https://c6a.mjzvlrihk.cc/`：**【暂不可行 / 落地页陷阱】**。实测为动态下发 Android APK / iOS 描述文件的推广落地页（内嵌 `LandingLiteSDK.min.js` 及 Base64 混淆 `landing-payload`），网页端无开放的内容列表与视频流 API，不适合直接作为网页解析源接入。
