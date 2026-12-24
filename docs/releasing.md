# 发布流程（Releasing）

> 一版一个主题：小幅多频。`VERSION` 是版本号的唯一来源，其余位置由
> `scripts/bump_version.py` 机械改；GitHub Release 的说明和校验和由 CI 从
> `CHANGELOG.md` 与构建产物生成，不再手工写 `RELEASE_NOTES_*.md`。

## 步骤

### 1. 改代码 + 写 CHANGELOG

- 功能/修复完成，本地验证。
- 在 `CHANGELOG.md` 顶部写新版本的节（**必须先写**，它直接成为 Release 说明）：

  ```markdown
  ## [1.3.2] - 2026-12-18

  **一句话主题。**

  ### Fixed — …

  - 条目
  ```

### 2. 提版本号

```powershell
py scripts/bump_version.py 1.3.2
```

会改：`VERSION`、`app/Lensing.App/Lensing.App.csproj`（Version/FileVersion/AssemblyVersion）、
`browser-extension/manifest.json`、`README.md` 的当前版本与下载文件名，
并用 `scripts/build_extension_crx.py` 重签 `installer/ext/Lensing.crx`
（需要仓库外的扩展私钥，默认 `D:\Downloads\Qoderfile\Lensing-extension-key.pem`，可用
`LENSING_EXTENSION_KEY` 指定；没有密钥时加 `--no-crx`，发版前在别的机器上补签）。

### 3. 本地构建与测试

```powershell
dotnet publish app/Lensing.Cli -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:DebugType=None -o dist/cli-1.4.0
Copy-Item dist/cli-1.4.0/lensing.exe lensing.exe   # 测试与打包用根目录的 lensing.exe
py tests/run_tests.py                     # CLI 76 例（约 3 分钟）
dotnet run --project tests/engine -c Release   # 桌面引擎 + API
dotnet run --project tests/state -c Release    # 状态库/日志/诊断（141 项）
```

可选预览打包（正式资产由 CI 构建，本地 dist 只用于核对）：

```powershell
dotnet publish app/Lensing.App -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:DebugType=None -o dist/app-<ver>
dotnet publish app/Lensing.App -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -p:DebugType=None -o dist/app-lite-<ver>
dotnet publish app/Lensing.Cli -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=false -p:DebugType=None -o dist/cli-lite-<ver>
py scripts/build_portable.py
py scripts/build_installer.py
py scripts/build_installer.py --lite   # 精简版安装包 Lensing-<ver>-setup-lite.exe（需 lite 发布产物）
```

### 4. 提交并推送

常规：

```bash
git add -A && git commit -m "release: 1.3.2 ..." && git push
```

`github.com:443` 被断、只有 `api.github.com` 通的机器上，用仓库内的 API 兜底脚本
（取 `git credential fill` 的令牌，不打印、不落盘；行尾按远端 blob 归一）：

```powershell
py scripts/push_api.py "release: 1.3.2 ..."
```

> API 推送的 commit 直接长在远端 main 上，本地 main 不会前进。之后用本机
> `tmp/sync_tree_*.py` 的方式把本地树对齐到远端（合成一个 `sync:` 提交）——
> 网络正常后尽量回到 `git push`，不要长期双轨。

等 main 上的 CI（GitHub Actions `build`）变绿，再打 tag。

### 5. 打 tag —— 之后全自动

常规：

```bash
git tag -a v1.3.2 -m "Lensing 1.3.2"
git push origin v1.3.2
```

API 兜底（校验远端 VERSION 与本地一致，建 annotated tag；`--wait` 会等 CI 跑完并检查结果）：

```powershell
py scripts/release_tag.py --wait
```

tag 推送触发 `.github/workflows/build.yml` 的第二次运行（`on: push: tags: v*`）：

1. 先校验 `v<VERSION>` 与 tag 名一致；
2. 照常构建 CLI / 测 CLI / 测引擎 / 发布桌面端 / 便携包 / 安装包 / 冒烟 / 扩展包 / 校验和；
3. `scripts/build_release_notes.py` 从 `CHANGELOG.md` 的对应节 + `dist/` 产物生成
   `dist/RELEASE_NOTES_<ver>.md`（下载列表 + 文件大小 + SHA-256 表）；
4. `gh release create` 发布正式 Release 并上传 5 个资产
   （`Lensing-<ver>-setup.exe`、`Lensing-<ver>-setup-lite.exe`、`Lensing-<ver>-win64.zip`、`Lensing-extension-<ext>.zip`、`SHA256SUMS.txt`）。

CI 失败就修 → 新 commit → main CI 绿 → 删旧 tag（`git push origin :refs/tags/v1.3.2`
或 API `DELETE /git/refs/tags/vX`）重打。

### 6. 收尾

- 到 Releases 页核对：标题 `Lensing <ver>`、正文、5 个资产大小。
- 更新 `STATUS.md`：快照（版本、CI run、Release id、资产大小）+ 顶部新节；提交并推送。
- 更新记忆（`cs101-turboget*.md`）。

## 工具清单

| 工具 | 作用 |
| :--- | :--- |
| `scripts/bump_version.py X.Y.Z` | 单点改版本号：VERSION / csproj / manifest / README / 重签 CRX；要求 CHANGELOG 节已存在 |
| `scripts/build_release_notes.py` | 由 CHANGELOG 节 + dist 产物生成 Release 说明（CI 里自动跑） |
| `scripts/release_tag.py [--wait]` | 通过 API 建 vX.Y.Z annotated tag（并可选等待 tag CI） |
| `scripts/push_api.py "msg"` | 把工作区改动经 Git Data API 推成一个 commit（git push 不通时的兜底） |
| `scripts/build_extension_crx.py` | 用仓库外私钥重签 `installer/ext/Lensing.crx` |
| `scripts/build_portable.py` / `build_installer.py [--lite]` / `build_extension_zip.py` / `build_release_sums.py` | 打包与校验和（CI 与本地共用；`--lite` 生成精简版安装包） |

## 注意

- 资产以 **CI 的 tag 运行产物** 为准（不同机器 dotnet publish 大小会差几 MB）。
- 扩展版本随主版本对齐（manifest 改了就要重签 CRX，否则安装器里的 CRX 与新版本不一致）。
- 安装目录的私有解析器 `resolvers/resolve.py` 不在仓库里：它变了要在装完后
  手工覆盖 `%LOCALAPPDATA%\Programs\Lensing\resolvers\resolve.py`（旧版先备份）。
- tag 一旦推送就会自动发 Release；先确认 main 的 CI 已经绿。
