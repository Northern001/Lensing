# 扩展商店上架材料

本目录是 TurboGet 浏览器扩展（Edge Add-ons / Chrome Web Store）的上架准备材料。扩展本身已经功能完整；提交需要开发者用自己的账号完成。

## 文件

- `privacy.md` — 隐私政策（商店必填，公开 URL 可用 GitHub 页面）
- `screenshots/` — 商店截图（1280×800）
- `icon300.png` — 商店图标（300×300，透明底；从 256px 图标缩放并锐化）
- `../dist/TurboGet-extension-<版本>.zip` — 商店上传包（只含运行文件）

## 商店信息（可直接复制）

**名称**：TurboGet 下载助手

**简短描述（≤132 字符）**：
> 把网页下载与媒体交给本机 TurboGet 多连接下载器：接管下载、嗅探网页媒体、音视频合并。

**详细描述**：

```text
TurboGet 下载助手是桌面下载器 TurboGet 的浏览器桥接扩展，需要先在本机运行 TurboGet（Windows x64 / win64）。

功能：
• 接管浏览器下载：浏览器新建的 http(s) 下载自动转交给本机 TurboGet，多连接分段加速。
• 网页媒体嗅探：列出当前页面实际请求的 m3u8 / mp4 / m4s / webm / flv 地址。
• 音视频合并：视频、音频分轨的页面可自动配对，交给本机 ffmpeg 合并为一个文件。
• 画质选择：显示 4K / 1080P / 480P 等实际画质，优先最高分辨率（取决于站点账号权限）。
• 任务可见：工具栏角标、弹窗与桌面 GUI 同步显示进度，可取消/查看。

隐私：
扩展只与本机 127.0.0.1 的 TurboGet API 通信；嗅探到的 URL 与请求头仅保存在扩展内存并发送给本机，不向任何外部服务器发送数据。
```

**分类**：生产力 / 工具
**主页**：https://github.com/Northern001/TurboGet
**支持**：https://github.com/Northern001/TurboGet/issues
**隐私政策 URL**：https://github.com/Northern001/TurboGet/blob/main/docs/store/privacy.md

## 权限说明（审核填写）

| 权限 | 理由 |
| :--- | :--- |
| `webRequest` | 观察页面媒体请求（m3u8/mp4/m4s 等），列出可下载地址；不修改请求/响应 |
| `*://*/*` | 媒体可能来自任意站点；只在用户访问的页面识别媒体，数据只发本机 |
| `scripting`、`activeTab` | 用户点击“检测当前页”时读取页面 DOM/性能条目/播放信息 |
| `tabs` | 确定当前标签页并展示媒体列表 |
| `downloads` | 用户开启接管后，取消浏览器下载并转交本机 TurboGet |
| `cookies`（0.11.2 起） | 提交下载时读取目标站点 Cookie（含 HttpOnly 登录态），仅发往 `127.0.0.1` 的本机 TurboGet，用于 GitHub 设置页等需登录的私有链接；不写入磁盘、不发送到任何远程服务器 |
| `storage` | 保存设置与临时媒体列表（`storage.session`，退出即清空） |
| `notifications`、`alarms`、`contextMenus` | 完成提示、角标刷新、右键菜单 |

**远程代码**：无。所有 JS 随扩展打包，不使用 `eval`、远程脚本或 `@require`。
**单一用途**：作为本机 TurboGet 下载器的浏览器桥接（接管下载 + 媒体嗅探 + 任务展示）。

## 提交流程

### Microsoft Edge Add-ons（免费）

1. 打开 https://partner.microsoft.com/dashboard/microsoftedge/overview ，用 Microsoft 账号注册开发者（免费）。
2. 新建扩展 → 上传 `dist/TurboGet-extension-<版本>.zip`。
3. 填写名称、简短/详细描述、分类、隐私政策 URL、支持 URL。
4. 上传 `screenshots/` 中的 1280×800 截图与 `icon300.png`。
5. 在“权限/备注”中粘贴上面的权限说明。
6. 提交审核（通常几个工作日）。

### Chrome Web Store（一次性 $5 注册费）

1. https://chrome.google.com/webstore/devconsole 注册开发者（$5）。
2. 上传同一个 zip，填写商店信息与“隐私权规范”表单（按上面的数据说明填写）。
3. 提交审核。

## 注意

- 审核可能因 `*://*/*` 广泛主机权限与下载接管要求补充说明；上面的权限理由就是为此准备的。
- 扩展不提供任何受版权保护内容的破解/去 DRM/去水印功能；只下载用户页面已经能访问的媒体。
- 若商店拒绝，仍可用开发者模式加载 `browser-extension/`（README 有步骤）。
