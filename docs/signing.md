# Exe 代码签名与 SmartScreen 说明

## 结论（先看这里）

**代码签名不等于去掉 SmartScreen。** Windows SmartScreen 依据「证书的受信任程度 + 该证书的下载声誉」判断：

| 方式 | 能否去掉 SmartScreen 警告 | 成本/门槛 |
| :--- | :--- | :--- |
| 不签名 | 下载后首次运行会警告 | 0 |
| **自签名证书** | **不能**。系统不信任该根证书，仍显示未知发布者；给别人装根证书更不现实 | 0，但不建议分发 |
| OV 代码签名证书（CA 签发） | 签名后仍会先警告，随着下载量积累声誉逐渐消失 | 约 $100–300/年，需实名/企业验证；私钥须硬件令牌或云签名 |
| EV 代码签名证书 | 基本可立即建立 SmartScreen 信誉 | 约 $300–600/年，验证更严 |
| 免费 OSS 签名（SignPath Foundation） | 可拿到 CA 证书；仍需声誉积累 | 免费，需开源项目申请与审核 |
| Microsoft Store / winget | 改变分发与安装方式，不改变 exe 自身的签名信誉 | 上架审核/清单 |

对个人/学生项目的现实建议（SignPath 申请步骤见 [signpath.md](signpath.md)）：

1. **不签名，但提供 SHA-256 校验和 + 解除锁定说明**（本仓库采用）；
2. 如果要签：优先申请 [SignPath Foundation](https://signpath.org/)（开源免费），或购买 Certum 的 Open Source Code Signing 证书；
3. 不要用自签名证书冒充“已签名可信任”。

## 用户侧：去掉“Windows 已保护你的电脑”提示

从浏览器下载的 zip/exe 会带 Mark-of-the-Web。解除锁定即可不再触发 SmartScreen：

```powershell
Unblock-File .\TurboGet-0.3.1-win64.zip
# 或：右键 zip → 属性 → 勾选“解除锁定” → 确定，然后解压
```

校验完整性：

```powershell
Get-FileHash .\TurboGet-0.3.1-win64.zip -Algorithm SHA256
# 与 Release 页面 SHA256SUMS.txt 对照
```

## 拿到证书后：怎么签

1. 安装 Windows SDK（提供 `signtool.exe`）；
2. 用仓库根目录的 `sign.ps1`：

```powershell
# 证书在 Windows 证书存储（推荐，私钥不落地）
.\sign.ps1 -Path .\turboget.exe -Thumbprint <证书指纹>

# 或使用 PFX（需要密码）
.\sign.ps1 -Path .\turboget.exe -Pfx .\codesign.pfx
```

脚本会执行 SHA-256 签名 + RFC3161 时间戳，并自动 `signtool verify /pa` 校验。

3. 重新打包 zip、更新 `SHA256SUMS.txt`，再上传 Release。**先签 exe，再压缩**；压缩后的 zip 不要再次签名。

## 验证签名

```powershell
Get-AuthenticodeSignature .\turboget.exe | Format-List Status, SignerCertificate, TimeStamperCertificate
# Status 应为 Valid
```
