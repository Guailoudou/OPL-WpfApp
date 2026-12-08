# 远程配置源目录

本目录用于在本仓库统一维护客户端拉取的远程配置文件，由 GitHub Actions 自动同步到 `Guailoudou/urlfile` 并回填旧版 `file/json/preset.json`：

- `nodes-v1.json` → `urlfile/file/json/nodes-v1.json`
- `tunnel-presets-v1.json` → `urlfile/file/json/tunnel-presets-v1.json`
- `releases/<AppVersion>.md` → `urlfile/file/releases/<AppVersion>.md`（版本号来自根目录 `Directory.Build.props`，例如 `1.0.6.md`）

## 使用说明

1. **首次自动迁移**：本目录初始不含上述数据文件。在满足触发条件时（推送 `master` 且 `Directory.Build.props` 版本升级或 OpenP2P 核心有更新，或在 GitHub Actions 手动触发 `workflow_dispatch` 选择 `sync-remote-config` / `publish`），工作流会自动从远端 `urlfile/file/json/preset.json` 拆分生成缺失文件、推送到 `urlfile`，并将新生成的文件回写到本目录（同时上传 `remote-config-bootstrap` 产物作为备份）。
2. **后续维护与更新**：
   - 修改 `nodes-v1.json`、`tunnel-presets-v1.json` 或 `releases/<AppVersion>.md` 并推送到 `master` 后，GitHub Actions 会自动校验、同步到 `urlfile` 并回填旧版 `preset.json`（经 `release` 环境审批）。
   - 发布新版本时，若尚未提前创建 `releases/<AppVersion>.md`，工作流会自动用旧 `preset.json` 中的 `uplog` 补齐该文件并回写到本目录，后续可直接编辑更新。
3. **本地校验**：详见 [docs/remote-config.md](../docs/remote-config.md)。
