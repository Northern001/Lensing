# 参与开发

Lensing 是 Windows x64 的 C++17 项目：WinHTTP + 原生 Win32 GUI + MV3 扩展。目标是“一个可靠的下载引擎 + 若干独立单体”，不是把功能堆进一个窗口。

## 环境

- Windows 10/11 x64
- MinGW-w64 g++（推荐 `D:\Programs\w64devkit`，Makefile 会拒绝非 x86_64 工具链）
- Python 3.10+（测试、打包、i18n 生成）
- 可选：ffmpeg（音视频合并/转码）、NSIS（安装包）、PowerPoint/Word（只用于文档）

## 构建与测试

```powershell
make -j8                 # lensing.exe + lensing-gui.exe（静态链接）
py tests/run_tests.py    # 54 个端到端用例
dotnet run --project tests/engine -c Release   # 桌面端引擎与本地 API（.NET 8 SDK，Windows / Linux 均可）
py scripts/build_portable.py
py scripts/build_installer.py
# 发布版冒烟：先退出正在运行的 Lensing；带 setup.exe 时本机不能已安装 Lensing
py tests/smoke_gui.py dist/app-<version>/lensing-gui.exe [dist/Lensing-<version>-setup.exe]
```

测试不依赖外网：`tests/range_server.py` 提供 Range/限速/故障/ETag/认证，`proxy_server.py`、`ftp_server.py`、`socks_server.py` 覆盖代理、FTP、SOCKS5。新增功能必须带可自动运行的用例；修 bug 先写能复现的断言。

## 代码约定

- C++17，`-Wall -Wextra`；不要引入第三方运行时依赖。新增依赖先讨论。
- 网络层只在 `src/http_client.*`、`src/downloader.*`、`src/socks_bridge.*`；GUI 不直接发网络请求。
- 用户可见字符串用 `T(L"中文源串")`，并在 `src/lang/zh-CN.txt` 与 11 份 TSV 中同步，运行 `py scripts/gen_i18n.py` 生成 `src/i18n.cpp`。
- 持久化必须原子：配置/任务/状态头用 `util::WriteFileAtomic`（临时文件 + `FlushFileBuffers` + `MoveFileEx`）。
- 凭据不写明文：使用 `src/secret.*` 的 DPAPI 封装；任务 URL 用 `urlsecret`，不要回退到明文密码。
- 改 `downloader.h` 等头文件后 `make` 会通过 `.d` 依赖自动重编；发布前仍建议 `make clean && make -j8`。

## 提交与发布

- 提交信息用英文短句，说明“为什么”；作者保持 `Northern001 <Northern001@users.noreply.github.com>`。
- 一个提交尽量只做一件事；UI 截图、文档与版本号分开提交。
- 发布前：`VERSION` 单点修改 → `py scripts/gen_i18n.py`（如改文案）→ `make clean && make -j8` → `py tests/run_tests.py` → 打包 → Release。
- 0.x 历史版本一律 `-demo`；1.0.0 起为稳定版。没有签名/安装包验证时不要宣称“已签名稳定版”。

## 安全

见 [SECURITY.md](SECURITY.md)。安全报告走私密渠道，不要在公开 Issue 贴令牌/隐私数据。
