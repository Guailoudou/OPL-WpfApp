# 远程配置拆分与迁移

在 OPL 仓库中用 Windows PowerShell 5.1 或 `pwsh` 运行脚本。准备一份 `urlfile` 的**本地副本**，其中应有实际使用的 `file/json/preset.json`。将示例路径和 `81` 换成你的副本路径及目标客户端的**本地 PVN**，不要用线上 `update.json` 的版本号代替。

```powershell
# 首次迁移：从旧 preset.json 生成缺少的独立文件。
.\scripts\Sync-RemoteConfig.ps1 -UrlfileRoot 'D:\scratch\urlfile-copy' -Pvn 81 -Bootstrap

# 编辑独立文件后：重新生成旧客户端使用的 preset.json。
.\scripts\Sync-RemoteConfig.ps1 -UrlfileRoot 'D:\scratch\urlfile-copy' -Pvn 81
```

`-Bootstrap` 只创建缺失的文件，不覆盖已存在的文件，也不改旧 `preset.json`。不带 `-Bootstrap` 时，三个独立文件必须齐全；脚本只回填旧文件的 `servers`、`presets` 和 `uplog`，保留旧版本号、下载地址、哈希和其他字段。加 `-WhatIf` 可以先预览写入。

| 文件 | 维护内容 |
| --- | --- |
| `file/json/nodes-v1.json` | `schemaVersion: 1`、`defaultNodeId` 和 `nodes`。每个节点有 `id`、`name`、`host`、`token`、`core`。`token` 使用十进制字符串，`core` 为 `current` 或 `legacy`。首次迁移从主机名生成小写 ID；**改名、换地址或排序时不要改 ID**。空目录的 `defaultNodeId` 填 `""`。 |
| `file/json/tunnel-presets-v1.json` | `schemaVersion: 1` 和 `presets`。每项包含 `name`、`note` 和 `tunnel`；隧道使用 `sPort`（1–65535）、`cPort`（0–65535；0 表示与 `sPort` 相同）和 `type`（`tcp` 或 `udp`）。 |
| `file/releases/<PVN>.md` | 对应 PVN 的发布说明，客户端按纯文本显示。首次迁移会用旧 `uplog` 填充缺失的文件。 |

旧客户端只对名为「主节点」的节点使用当前核心。生成兼容文件时，脚本会把默认的 `current` 节点（没有则取第一个 `current` 节点）映射为「主节点」。其他 `current` 节点仍留在新目录中，不写入旧文件；旧格式中的冲突名称会加后缀。

刷新时，新客户端依次尝试主站和镜像、该文件上一次有效的缓存，最后才回退到旧 `preset.json` 的对应内容。已有有效新缓存时，暂时断网不会恢复已删除的旧节点。用户选过的节点靠 ID 保留；如果被移除，客户端会提示，不会自动换节点或断开当前连接。

脚本不读取或修改 `file/json/notice.json`、`file/json/update.json`，不提交、不推送、不部署。更新检查已独立，但仍走现有 `update.json` 和校验流程；签名更新清单不在本次迁移范围内。

### 本地验证

在还原 OPL 的 NuGet 依赖后，可以运行：

```powershell
powershell.exe -NoProfile -NonInteractive -File .\tests\Test-RemoteConfigSync.ps1
dotnet run --project .\tests\RemoteConfig.Tests.csproj --configuration Release
```

迁移测试使用临时目录中的假数据，结束后清理，不访问线上文件。
