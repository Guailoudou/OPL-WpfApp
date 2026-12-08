# 远程配置拆分、自动迁移与维护

节点目录、隧道预设和发布说明统一在本仓库的 `remote-config/` 目录维护，由 GitHub Actions（[`.github/workflows/publish.yml`](../.github/workflows/publish.yml)）自动同步到 `Guailoudou/urlfile` 并回填旧客户端使用的 `file/json/preset.json`。

## 1. 目录与文件说明

| 本仓库路径 | 同步到 `urlfile` 路径 | 维护内容 |
| --- | --- | --- |
| `remote-config/nodes-v1.json` | `file/json/nodes-v1.json` | `schemaVersion: 1`、`defaultNodeId` 和 `nodes`。每个节点有 `id`、`name`、`host`、`token`、`core`。`token` 使用十进制字符串，`core` 为 `current` 或 `legacy`。首次迁移从主机名生成小写 ID；**改名、换地址或排序时不要改 ID**。空目录的 `defaultNodeId` 填 `""`。 |
| `remote-config/tunnel-presets-v1.json` | `file/json/tunnel-presets-v1.json` | `schemaVersion: 1` 和 `presets`。每项包含 `name`、`note` 和 `tunnel`；隧道使用 `sPort`（1–65535）、`cPort`（0–65535；0 表示与 `sPort` 相同）和 `type`（`tcp` 或 `udp`）。 |
| `remote-config/releases/<AppVersion>.md` | `file/releases/<AppVersion>.md` | 对应版本的发布说明，客户端按纯文本显示。文件名必须是 `<MAJOR.MINOR.PATCH>.md`（如 `1.0.6.md`）且内容非空，默认版本取自根目录 `Directory.Build.props`。 |

## 2. GitHub Actions 自动迁移与后续更新

### 首次自动迁移

初始状态下本仓库的 `remote-config/` 不包含数据文件，不会因普通代码合并提前触发发布。以下任一方式会触发自动迁移（均需经 `release` 环境审批）：

1. **随版本发布自动迁移**：推送到 `master` 且根目录 `Directory.Build.props` 中的 `<AppVersion>` 递增，或 OpenP2P 核心版本更新时，工作流自动执行迁移与同步。
2. **手动触发迁移**：在 GitHub Actions 中手动运行 `Build and Publish`（`workflow_dispatch`），将 `mode` 选择为 `sync-remote-config`（仅迁移/同步远程配置，不构建程序）或 `publish`（同时检查程序/核心更新并同步配置）；`sync-remote-config` 模式下还可通过 `version` 输入覆盖目标版本号（默认读取 `Directory.Build.props`）。

自动迁移执行流程：

1. 使用 `scripts/Publish-RemoteConfig.ps1` 将本仓库 `remote-config/` 中已存在的文件覆盖到 `urlfile`；
2. 对缺失的 `nodes-v1.json`、`tunnel-presets-v1.json` 或 `releases/<AppVersion>.md` 调用 `Sync-RemoteConfig.ps1 -Bootstrap` 从远端 `urlfile/file/json/preset.json` 自动拆分生成；
3. 调用 `Sync-RemoteConfig.ps1` 校验全部三个文件，并仅回填 `preset.json` 的 `servers`、`presets`、`uplog` 字段（保留版本号、下载地址、哈希等其他元数据）；
4. 使用 `URLFILE_TOKEN` 推送到 `Guailoudou/urlfile` 的 `main` 分支；
5. 将自动拆分生成的缺失文件回写到本仓库 `remote-config/`（提交信息带 `[skip ci]`），并上传 `remote-config-bootstrap` 构建产物作为备份（若目标分支启用了分支保护导致无法直接回写，工作流会输出警告但不阻断发布，可下载该产物通过 PR 提交）。

### 后续更新

- **修改节点、隧道预设或发布说明**：直接编辑本仓库的 `remote-config/nodes-v1.json`、`remote-config/tunnel-presets-v1.json` 或 `remote-config/releases/<AppVersion>.md`：
  - 提交 PR 时，`build` 任务会自动校验本地 `remote-config/` 格式并构建解决方案；
  - 合并/推送到 `master` 后，`check` 任务会检测到 `urlfile` 需要更新，经 `release` 环境审批后自动同步到 `urlfile` 并回填 `preset.json`（无需升级版本号，也不必重新编译客户端）。
- **发布新版本**：
  - 仅需修改根目录 `Directory.Build.props` 中的 `<AppVersion>`（如 `1.0.6` → `1.0.7`），推荐同时新建 `remote-config/releases/<AppVersion>.md`；
  - 若未提前创建 `remote-config/releases/<AppVersion>.md`，工作流会自动从 `urlfile/file/json/preset.json` 的旧 `uplog` 补齐 `file/releases/<AppVersion>.md` 并回写到本仓库，后续可直接编辑更新。

## 3. 旧客户端兼容与客户端刷新规则

- **旧客户端更新兼容**：`update.json` 同时写入 `appVersion`（如 `"1.0.6"`）和自动推导的整数 `version`（按 `Major * 1_000_000 + Minor * 1_000 + Patch` 生成，例如 `1.0.6` → `1000006`），确保原 PVN ≤ 81 的旧客户端仍可正常检测到更新并升级到新版。
- **旧客户端节点映射**：旧客户端只对名为「主节点」的节点使用当前核心。生成兼容文件时，脚本会把默认的 `current` 节点（没有则取第一个 `current` 节点）映射为「主节点」。其他 `current` 节点仍留在新目录中，不写入旧文件；旧格式中的冲突名称会加后缀。
- **客户端刷新回退**：刷新时，新客户端依次尝试主站和镜像、该文件上一次有效的缓存，最后才回退到旧 `preset.json` 的对应内容。已有有效新缓存时，暂时断网不会恢复已删除的旧节点。用户选过的节点靠 ID 保留；如果被移除，客户端会提示，不会自动换节点或断开当前连接。

同步脚本不读取或修改 `file/json/notice.json`、`file/json/update.json`。更新检查已独立，仍走现有 `update.json` 和校验流程。

## 4. 本地手动执行与校验

也可以在本地使用 Windows PowerShell 5.1 或 `pwsh` 直接运行脚本（准备一份 `urlfile` 本地副本）：

```powershell
# 校验本仓库 remote-config/（无需 urlfile 副本）
.\scripts\Publish-RemoteConfig.ps1 -ValidateLocal

# 对本地 urlfile 副本执行覆盖、缺失迁移、回填 preset.json（加 -SyncBack 会把缺失文件回写到 remote-config/）
.\scripts\Publish-RemoteConfig.ps1 -UrlfileRoot 'D:\scratch\urlfile-copy' -SyncBack

# 也可直接调用底层同步脚本（支持 -WhatIf 预览）
.\scripts\Sync-RemoteConfig.ps1 -UrlfileRoot 'D:\scratch\urlfile-copy' -Version 1.0.6 -Bootstrap
.\scripts\Sync-RemoteConfig.ps1 -UrlfileRoot 'D:\scratch\urlfile-copy' -Version 1.0.6
```
