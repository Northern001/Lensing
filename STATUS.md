# TurboGet 当前状态与交接（STATUS）

> 更新：2026-12-09。这个文件是长期项目的「接续入口」：新会话先读它和 [ROADMAP.md](ROADMAP.md)，再动手。

## 快照

- 版本：**0.3.1-demo**（0.x 一律带 `-demo`，见 `VERSION`）
- 仓库：https://github.com/Northern001/TurboGet（Public，main）
- HEAD：`7823e23` 之后的最新提交；tags：`v0.1-demo`、`v0.2-demo`、`v0.3-demo`、`v0.3.1-demo`
- 最新 Release：v0.3.1-demo（Pre-release），附带 `TurboGet-0.3.1-demo-win64.zip` 与 `SHA256SUMS.txt`
- CI：GitHub Actions `build` 绿色（MSYS2/MinGW 构建 + 15 用例 + 打包）
- 测试：`py tests/run_tests.py` → **16/16**（main 含未发布 0.4 增量）
- 基准：16 MiB、每连接 2 MiB/s，1 vs 8 连接约 **5–7.4x**
- 浏览器扩展：Edge 主配置已装（未打包、开发者模式），版本 **0.3.1**，ID `gjkcpjgebdbihimlaegegcbpekcihkic`
- 本地 serve：`start-server.bat [目录]`（默认 8765）；桌面可能有一个 “TurboGet Server” 窗口

## 已完成（简）

- 0.1：多连接分段、续传、重试、SHA-256、回退、单测 12 项
- 0.2：`serve` 本地 API、Edge/Chrome 扩展、下载接管、`--header`、任务进度/取消
- 0.3：文件名解析（Content-Disposition/RFC 5987/最终 URL/CT、GBK/Latin-1 乱码回转）、serve 自动重名
- 0.3.1：接管前探活（serve 离线保留下载、交接失败恢复）、`start-server.bat`、免安装 zip + 校验和、CI、SignPath 申请指南
- **0.4 进行中（未发布）**：探针测速 + 分片自适应（含续传沿用旧分片）、`-c 0` 自动；16/16 通过
- 文档：README、CHANGELOG、docs/signing.md、docs/signpath.md、docs/benchmark.md、docs/transcript.md

## 环境与命令（本机 Windows，重要）

```powershell
cd D:\Downloads\Qoderfile\TurboGet
make                          # MinGW-w64 g++ 16.2；-static 生成 turboget.exe
py tests/run_tests.py         # 15 个端到端用例 + 基准
py scripts/build_portable.py  # dist\TurboGet-<VERSION>-win64.zip + SHA256SUMS.txt
.\turboget.exe serve --port 8765 --dir D:\Downloads
```

**Git 推送的 TLS 坑**：本机 Qoder 自带 MSYS2 git 在 Windows Schannel 下会报
`CRYPT_E_NO_REVOCATION_CHECK`。解决：把系统根证书导出为 PEM，再用 OpenSSL 后端推送：

```powershell
# 一次性导出（%TEMP%\win-roots.pem，重启后可能消失）
$out = Join-Path $env:TEMP 'win-roots.pem'
$sb = New-Object System.Text.StringBuilder
foreach ($store in @('Cert:\LocalMachine\Root','Cert:\CurrentUser\Root')) {
  Get-ChildItem $store | ForEach-Object {
    [void]$sb.AppendLine('-----BEGIN CERTIFICATE-----')
    [void]$sb.AppendLine([Convert]::ToBase64String($_.RawData, 'InsertLineBreaks'))
    [void]$sb.AppendLine('-----END CERTIFICATE-----')
  }
}
[IO.File]::WriteAllText($out, $sb.ToString())
```

```powershell
git -c http.sslBackend=openssl -c http.sslCAInfo="$env:TEMP\win-roots.pem" push origin main
```

**中文提交作者**：不要用 bash 直接传中文环境变量（会被存成 GBK 乱码）。用 Python `subprocess` 设置
`GIT_AUTHOR_NAME=Northern001 / GIT_AUTHOR_EMAIL=Northern001@users.noreply.github.com` 提交，或提交后重写。
GCM 凭据已缓存；API 操作用 `git credential fill` 取 token，勿落盘。

**扩展调试**：改 `browser-extension/` 后在 `edge://extensions` 的卡片点「重新加载」；重启 Edge 若提示
“关闭开发人员模式下的扩展”，选「以后再说」。本会话键盘/鼠标注入被系统限制，UI 自动化要用 UIA
（ValuePattern/Invoke/SelectionItem）＋对标准控件发 Win32 消息；扩展选择器的默认目录是 `D:\图片\o`。

**与 IDM**：两者都有浏览器接管，二选一。测 TurboGet 接管时关闭 IDM 的 Edge 集成，或只保留一种接管。

## 待办（人）

1. **Canvas 提交**：PDF + `.md/.docx` + 仓库链接；仓库已公开。
2. **AI 声明**：README 与 SUBMISSION 里「本人完成的设计、修改与判断」仍是占位，需按实际填写；
   交前亲自跑一遍测试、读 `src/downloader.cpp` / `src/filename.cpp` 关键段。
3. **PDF 版本对齐**：当前 PDF/DOCX 是 v0.3-demo 快照；仓库已到 0.3.1。提交前要么重出到 0.3.1，
   要么在封面注明「代码 0.3.1 / 文档 0.3.0 快照」。截图仍显示 0.3-demo。
4. **SignPath（可选）**：见 `docs/signpath.md`；证书未申请。审核看外部声量，先积累真实使用。

## 下一步（代码）

0.4 已完成探针测速 + 分片自适应（未发布）。剩下：

1. 动态细分（大片折半放回队列）
2. 连接数自适应（带上下限）
3. `--limit` 全局限速
4. `tests/bench_report.py` 多参数基准报告
5. 回归 16+ 用例与基准不退化后，发 `v0.4-demo`

## 文件地图

```text
src/            main / downloader / http_client / api_server / filename / sha256 / progress / util
browser-extension/  MV3 扩展（背景、弹窗、图标）
tests/          range_server.py（Range/限速/故障/CD）、run_tests.py（15 用例）
scripts/        build_portable.py
docs/           signing.md、signpath.md、benchmark.md、transcript.md、portable-quickstart.txt
ROADMAP.md      长期路线与验收标准
STATUS.md       本文件
VERSION         0.3.1-demo
CHANGELOG.md    版本记录（Unreleased 段）
```
