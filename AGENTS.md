# 项目开发规则

## 1. 测试文件管理
- 需要验证脚本、工作流或代码逻辑时，测试文件必须创建在临时目录中运行，**用完后立即删除**。
- **禁止将测试文件提交或保留在 Git 仓库中**（包括 `tests/` 目录及任何临时测试脚本、测试工程或测试产物）。
- 仓库内的 GitHub Actions 仅执行生产代码构建与生产脚本自带的校验（如 `scripts/Publish-RemoteConfig.ps1 -ValidateLocal`），不依赖仓库内的测试文件。

## 2. 版本号规范
- 项目统一采用 **3 段语义化版本（SemVer：`MAJOR.MINOR.PATCH`，如 `1.0.6`）**，不再使用单独的手动递增更新号（PVN）。
- **唯一版本来源**：根目录 `Directory.Build.props` 中的 `<AppVersion>`。每次发版只需修改这一处，禁止在 `AssemblyInfo.cs`、`net.cs` 或 XAML 中重复硬编码版本号。
- **编译自动注入**：`Directory.Build.targets` 会自动将 `WpfApp1` 与 `updata` 的 `AssemblyVersion`、`AssemblyFileVersion` 设为 `<AppVersion>.0`，`AssemblyInformationalVersion` 设为 `<AppVersion>`；运行时统一通过 `userdata.AppVersion` 读取。
- **旧客户端兼容**：`update.json` 中的整数 `version` 字段由构建/发布流程按 `Major * 1_000_000 + Minor * 1_000 + Patch` 自动推导（例如 `1.0.6` → `1000006`），仅用于兼容仍按整数比对版本的旧客户端（原 PVN ≤ 81），禁止手动维护。
- **发布产物与发布说明命名**：
  - 主程序更新包：`<AppVersion>.zip`（例如 `1.0.6.zip`）
  - 发布说明文件：`remote-config/releases/<AppVersion>.md`（同步至 `urlfile/file/releases/<AppVersion>.md`）

## 3. 远程配置维护
- 远程节点、隧道预设和发布说明统一在本仓库 `remote-config/` 目录维护（`nodes-v1.json`、`tunnel-presets-v1.json`、`releases/<AppVersion>.md`），由 `.github/workflows/publish.yml` 校验并同步至 `Guailoudou/urlfile`，同时回填兼容旧客户端的 `preset.json`。
