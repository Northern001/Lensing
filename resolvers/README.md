# resolvers/

外部网盘解析器放这里，Lensing 核心不包含任何网盘私有实现。

- 协议、云析（YunX）方法抽象、风控/法律边界：见 [../docs/netdisk.md](../docs/netdisk.md)
- 模板：`example.py`（复制成 `resolve.py` 后实现具体网盘，`resolve.py` 已在 `.gitignore`）
- 本机可能已有私有的 `resolve.py`（夸克/UC 等），它不会随仓库分发；夸克/UC 实测：列表匿名可读，直链需要本人 Cookie（GUI 高级选项或 `cookies.json`）
- 自动发现：`resolvers/resolve.exe`，或 `resolvers/resolve.py`（需要 `py.exe`/`python.exe`）
- 调试：`lensing resolve <url> --cookie "..." --resolver "py .../resolve.py"`；设 `LENSING_RESOLVER_DEBUG=1` 可写 `resolve.log`

不要把 Cookie、提取码或账号信息提交进仓库；解析器是任意本机程序，只放你信任的代码。
