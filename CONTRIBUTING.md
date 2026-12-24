# 参与开发

Lensing 是 Windows x64 的下载管理器：C# / .NET 10（WPF 桌面端 + `Lensing.Core` 共享内核 + `Lensing.Cli` 命令行）+ MV3 浏览器扩展。目标是“一个可靠的下载引擎 + 若干独立单体”，不是把功能堆进一个窗口。

## 环境

- Windows 10/11 x64
- .NET SDK 10.0.405（`global.json` 固定特性带 `10.0.4xx`，`rollForward: latestFeature` 跟随补丁；本机装在 `D:\Programs\dotnet`）
- Python 3.10+（测试、打包、i18n 生成）
- 可选：ffmpeg（音视频合并/转码）、Inno Setup 7（安装包，`ISCC.exe`）、PowerPoint/Word（只用于文档）

## 构建与测试

```powershell
dotnet publish app/Lensing.Cli -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:DebugType=None -o dist/cli-<version>
Copy-Item dist/cli-<version>/lensing.exe lensing.exe   # 测试与打包用根目录的 lensing.exe
py tests/run_tests.py                                  # 88 个端到端用例（C# CLI）
dotnet run --project tests/engine -c Release           # 桌面端引擎与本地 API（104 项，Windows / Linux 均可）
dotnet run --project tests/state -c Release            # 状态库/日志/诊断（141 项检查，Windows：DPAPI）
dotnet publish app/Lensing.App -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:DebugType=None -o dist/app-<version>
py scripts/build_portable.py
py scripts/build_installer.py
# 发布版冒烟：先退出正在运行的 Lensing；带 setup.exe 时本机不能已安装 Lensing
py tests/smoke_gui.py dist/app-<version>/lensing-gui.exe [dist/Lensing-<version>-setup.exe]
```

测试不依赖外网：`tests/range_server.py` 提供 Range/限速/故障/ETag/认证，`proxy_server.py`、`ftp_server.py`、`socks_server.py` 覆盖代理、FTP、SOCKS5。新增功能必须带可自动运行的用例；修 bug 先写能复现的断言。完整发布流程见 [docs/releasing.md](docs/releasing.md)。

## 代码约定

- 内核在 `app/Lensing.Core`（不引用 WPF），桌面端 `app/Lensing.App` 与命令行 `app/Lensing.Cli` 共用；不要把界面类型塞回内核。
- 网络请求走 `SocketsHttpHandler`（HTTP/HTTPS/SOCKS5）或系统 `curl.exe`（FTP/FTPS）；界面不直接发网络请求。
- 用户可见字符串走 `Loc`（`app/Lensing.Core/Loc.cs` 与 XAML）；改文案后运行 `py scripts/gen_loc.py`，并用 `check_loc_cs.py` / `check_loc_xaml.py` 核对。
- 状态保存在程序目录的 SQLite 库 `Lensing.db`（`StateDb.cs`：settings/tasks/meta 三张表，`PRAGMA user_version` 做 schema 迁移；旧 `Lensing.ini`/`Lensing.tasks.json` 只在首次导入且保留原文件）；凭据值加密后再入库。不要绕过 `StateDb` 直接写库。
- 日志走 `AppLog`（`app.log` + `Lensing.log.jsonl`，按类别/级别记录，异常带堆栈）；新功能的失败路径请 `AppLog.Warn/Error("类别", …)`，别静默 `catch {}`。诊断包在 `Diagnostics.cs`，新增字段注意脱敏。
- 跨进程同名输出由 `%TEMP%\Lensing-locks` 占位锁保护。
- 凭据不写明文：令牌/代理/网盘登录态用 `Secret`（DPAPI）封装。
- 改动内核签名后，`tests/engine`（直接编译 Core 源文件 + Stubs）可能也要同步。

## 提交与发布

- 提交信息用英文短句，说明“为什么”；作者保持 `Northern001 <Northern001@users.noreply.github.com>`。
- 一个提交尽量只做一件事；UI 截图、文档与版本号分开提交。
- 发布前：在 `CHANGELOG.md` 写新节 → `py scripts/bump_version.py X.Y.Z`（VERSION、3 个 csproj、manifest、README、重签 CRX）→ 本地构建与测试 → `py scripts/push_api.py "..."` 推送 → main CI 绿 → `py scripts/release_tag.py --wait` 建 tag 并等 tag CI 自动发布 Release；详见 [docs/releasing.md](docs/releasing.md)。
- 0.x 历史版本一律 `-demo`；1.0.0 起为稳定版。没有签名/安装包验证时不要宣称“已签名稳定版”。

## 安全

见 [SECURITY.md](SECURITY.md)。安全报告走私密渠道，不要在公开 Issue 贴令牌/隐私数据。
