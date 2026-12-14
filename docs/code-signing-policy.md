# Lensing 代码签名政策 / Code Signing Policy

Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

Lensing 正在申请 SignPath Foundation 的免费开源代码签名；审核通过并接入 CI 后，GitHub Releases 中的 Windows 构建（`lensing.exe`、`lensing-gui.exe` 与 Inno Setup 安装包）将由 SignPath Foundation 的证书签名。当前已发布版本仍未签名。

## 角色与审批

- 项目维护者 / 作者 / 审核者 / 签名批准者：Northern001（GitHub: [@Northern001](https://github.com/Northern001)）。
- 所有发布构建由 GitHub Actions 从本仓库源码构建；签名请求必须由维护者手动批准，不签任何非 CI 产物。
- 证书仅用于本项目的 Windows 二进制；不签第三方代码、破解工具或恶意软件。

## 构建与验证

- CI：https://github.com/Northern001/Lensing/actions
- 构建脚本：`Makefile`（CLI）、`app/Lensing.App`（WPF）、`scripts/build_installer.py`（安装包）。
- 用户可用 `Get-AuthenticodeSignature` 或 `signtool verify /pa` 核对签名，并用 Release 页的 `SHA256SUMS.txt` 核对哈希。

## 隐私

Lensing 不含遥测或广告；设置、任务与登录态只存本机。详见[隐私政策](privacy.md)。安装/卸载说明见 README；卸载时询问是否删除本机数据。

## 联系

问题或安全报告：https://github.com/Northern001/Lensing/issues
