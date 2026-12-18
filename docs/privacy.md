# Lensing 隐私政策 / Privacy Policy

生效日期：2026-12-18

Lensing 是一个在本机运行的 Windows 下载管理器。桌面程序、命令行和浏览器扩展都不包含遥测、广告或第三方统计 SDK；开发者不会收集、上传或出售用户数据。

## 桌面程序与 CLI

- 设置、任务列表、代理/令牌、网盘登录态保存在用户本机程序目录的 SQLite 状态库 `Lensing.db`（1.6.0 起；此前为 `Lensing.ini` / `Lensing.tasks.json`，升级时自动导入并保留原文件作备份）；登录 Cookie 与密码使用 Windows DPAPI 加密，只有当前 Windows 用户能解密。
- 运行日志与诊断包只保存在本机（程序目录 `app.log` / `Lensing.log.jsonl`；导出的诊断 zip 由用户自己决定是否分享）。诊断包会自动隐藏令牌、Cookie、密码、代理账号与 URL 查询参数，不会自动上传到任何地方。
- 下载内容只写入用户选择的本地目录；下载地址、Referer、Cookie、User-Agent 只发送给用户要访问的目标站点。
- 外部解析器/提取器是用户本机配置的程序，Lensing 只在本机启动它们，不向开发者回传输入输出。
- 检查更新时只访问 GitHub Releases API，不携带账号或本机文件信息。

## 浏览器扩展

扩展只与本机 `http://127.0.0.1:<端口>` 的 Lensing API 通信，不向远程服务器发送数据。扩展读取的媒体 URL、请求头、目标站点 Cookie、设置与任务状态及其保留方式，详见[扩展隐私政策](store/privacy.md)。

## 第三方站点

使用网盘登录或解析时，Lensing 会按用户操作访问对应网盘/站点的页面与接口；这些站点有自己的隐私政策，其数据处理不受 Lensing 控制。

## 联系方式

问题或数据删除请求：https://github.com/Northern001/Lensing/issues
