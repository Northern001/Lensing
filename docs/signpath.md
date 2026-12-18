# SignPath Foundation 免费 OSS 代码签名：申请与接入

## 先评估：值不值得申请

SignPath Foundation 对开源项目免费签名，但审核非常看重**外部可见的使用证据**：GitHub star/fork/贡献者、第三方文章或讨论、持续活跃度等。已有新项目因「缺少外部验证」被拒的真实案例（拒绝不代表项目质量差）。

Lensing 目前是新课设项目，公开声量有限，直接申请**可能被拒**。建议：

- 先积累真实使用与反馈（同学使用、issue、转载/讨论），再申请成功率更高；
- 申请本身免费，准备好材料可以试一次；
- 同时保留「解除锁定 + SHA256 校验」的分发方式（见 `docs/signing.md`）。

## 前置条件（本仓库已具备/已补）

- [x] 公开仓库 + OSI 许可证（MIT）
- [x] README、Release 下载页
- [x] **CI 可构建**：`.github/workflows/build.yml` 在 GitHub Actions 的 Windows runner 上用 MSYS2/MinGW 构建并跑测试
- [ ] SignPath 只签「由 CI 构建的产物」，本地手工上传的 exe 不会被接受

## 申请步骤

1. 打开 https://signpath.org/apply （首页 「Apply」入口）。
2. 用维护者邮箱注册/登录 SignPath.io。
3. 填写项目信息（建议文案）：

| 字段 | 建议填写 |
| :--- | :--- |
| Project name | Lensing |
| Repository URL | https://github.com/Northern001/Lensing |
| License | MIT（OSI-approved），链接到仓库 LICENSE |
| Download / release URL | https://github.com/Northern001/Lensing/releases |
| Project description | Lensing is a Windows 10/11 multi-connection segmented downloader written in C#/.NET 10 (WPF) with a C# CLI on the same shared core. It supports HTTP/HTTPS, HLS, DASH, FTP, netdisk share links and a browser extension for Edge/Chrome. Distributed as a per-user Inno Setup installer, a portable zip and an extension package; the repository includes a 54-case end-to-end test suite. |
| Build / CI | GitHub Actions (`.github/workflows/build.yml`), artifacts built from source on `windows-latest` |
| Maintainer | Northern001（GitHub），联系方式见账号 |
| 期望签名对象 | `lensing.exe`、`lensing-gui.exe` 与 Inno 安装包 `Lensing-<version>-setup.exe`（安装包在 GUI 签名后构建） |

4. 提交后等回执（通常几天到两周）；审核可能追问「外部引用/使用证据」，也可能要求补充构建说明。
5. 结果：通过 / 拒绝 / 补充材料。整体周期可能一个月以上。

## 通过后的配置

1. SignPath.io 会给你一个组织；创建：
   - Project：`lensing`
   - Artifact configuration：签名对象为 `lensing.exe`
   - Signing policy：如 `release-signing`（要求产物来自 CI）
   - Certificate：由 SignPath Foundation 签发（私钥在 SignPath HSM，发布者显示 SignPath Foundation）
2. 在 GitHub 仓库安装 **SignPath GitHub App**。
3. 在 SignPath 创建 API Token，存到仓库 Secrets：`SIGNPATH_API_TOKEN`；组织/项目/策略的 slug 存到 Variables。
4. 在 CI 里「先构建 exe → 提交签名 → 用签名后的 exe 打包 zip」。GitHub Action 模板（字段名以获批后的 SignPath 文档为准）：

```yaml
- name: Upload unsigned exe
  uses: actions/upload-artifact@v4
  with:
    name: unsigned-exe
    path: lensing.exe

- name: Sign with SignPath
  uses: signpath/github-action-submit-signing-request@v1
  with:
    api-token: ${{ secrets.SIGNPATH_API_TOKEN }}
    organization-id: ${{ vars.SIGNPATH_ORG_ID }}
    project-slug: lensing
    signing-policy-slug: release-signing
    artifact-configuration-slug: exe
    github-artifact-id: ${{ steps.upload.outputs.artifact-id }}
    wait-for-completion: true
    output-artifact-directory: signed

- name: Package signed build
  run: python scripts/build_portable.py   # 调整为使用 signed/ 下的 exe
```

5. 校验：`Get-AuthenticodeSignature .\lensing.exe` 应为 `Valid`；重新生成 `SHA256SUMS.txt` 并更新 Release。

## 署名要求（通过后必须加）

在 README 和 Release 说明中加入：

```text
Free code signing provided by SignPath.io, certificate by SignPath Foundation
```

## 预期与现实

- 证书发布者是 **SignPath Foundation**，不是个人名字；
- 证书属 OV 级别：SmartScreen 信誉仍需下载量积累，刚签完未必立刻无警告；
- 自签名证书仍然无效（见 `docs/signing.md`）；
- 如果急需「立刻不弹」，现实方案仍是让用户先 `Unblock-File`。

## 备选

- Certum Open Source Code Signing：低价（约几十欧/年），需实名验证，私有密钥硬件/云签名；
- EV 证书：基本即时建立 SmartScreen 信誉，但价格高、验证严；
- Microsoft Store / winget：改变分发方式，不改变 exe 自身签名信誉。

## 2026-12-14 申请准备（Lensing 1.1.38）

申请入口：https://signpath.org/apply.html（HubSpot 表单）。

| 字段 | 值 |
| :--- | :--- |
| Project Name | Lensing Download Manager |
| Repository URL | https://github.com/Northern001/Lensing |
| Homepage URL | https://github.com/Northern001/Lensing |
| Download URL | https://github.com/Northern001/Lensing/releases/latest（页面需含 SignPath 署名） |
| Privacy Policy URL | https://github.com/Northern001/Lensing/blob/main/docs/privacy.md |
| Tagline | A Windows download manager with segmented transfers, HLS/DASH and browser integration. |
| Category | Productivity |
| Maintainer Type | Individual maintainer(s) |
| Build System | GitHub Actions |
| Description | Lensing is an open-source Windows download manager for HTTP/HTTPS, HLS, DASH, FTP and netdisk share links. It uses multi-connection segmented transfers with resume, supports browser integration and a command-line interface, and stores all settings and credentials locally. The desktop app is C#/.NET 10 + WPF; the CLI is C# on the same shared core. Distributed under the MIT license via GitHub Releases as a per-user installer, portable zip and browser extension. |
| Reputation | GitHub repo (MIT, created 2026-12-09): 3 stars, 0 forks; 89 releases, 475 asset downloads; GitHub Insights last 14 days: 43 unique visitors, 420 unique cloners; CI on every push with 54 E2E tests. No third-party coverage yet; new project used by a small group of testers. |

署名文案（README、Release、通过后安装包）：

```text
Free code signing provided by SignPath.io, certificate by SignPath Foundation
```

通过后的 CI 顺序（草案）：

1. `make` + `dotnet publish` 产出未签名 `lensing.exe`、`lensing-gui.exe`。
2. 把两者作为一个 GitHub Actions artifact 上传；SignPath 用同一 artifact configuration 签两个 exe。
3. 下载签名后的 exe，替换 `dist/app-<ver>/lensing-gui.exe`，再运行 `scripts/build_installer.py` 生成安装包。
4. 把安装包再次提交 SignPath（或用一个包含三个文件的 artifact configuration 一次签完）。
5. 重新打便携 zip、生成 `SHA256SUMS.txt`，`signtool verify /pa` 全部通过后再发布 Release。

注意：SignPath 只签 CI 构建产物；本地手工上传的 exe 不接受。当前项目公开声量小（3 stars、无第三方报道），审核可能被拒；被拒不影响现有「SHA-256 + 解除锁定」分发方式。
