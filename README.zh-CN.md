<div align="center">

# oh-my-computer-use

**给 AI Agent 一块属于它自己的 Windows 桌面——装在一个随时可见的小窗里。**

一个 MCP 服务器。接入你的 Agent，它就获得 15 个工具：观察、点击、打字、等待条件出现——全部发生在小窗里的隔离沙箱会话中，**不碰你真实的桌面**。

[下载](../../releases) · [接入你的 Agent](#-接入你的-agent) · [安全模型](#安全模型)

[English](README.md) · 简体中文

</div>

---

## 这是什么

**oh-my-computer-use**（内部组件名 omo-pip）解决一个具体问题：

> 当你让 AI Agent 替你操作电脑时，它工作在一个你看不见、也随时可能失控的环境里，要么就是直接给你按个暂停 “Agent正在操作电脑，人类请靠边让开”。

它把一个**隔离的 Windows 子会话**装进一个置顶小窗。Agent 通过 MCP 协议获得 15 个工具：截图、读 UI 树、点查控件、等待条件出现、点击/打字/滚动/拖拽——全部发生在小窗里的沙箱会话中。

小窗顶栏有一个红色切断按钮。任何时候你觉得不对劲，按一下，鼠标键盘控制权立刻回到你手里。

<div align="center">
<img src="docs/architecture.svg" alt="架构图" width="640">
</div>

## ✨ 特性

### 👁 观察——让 Agent 看得见

- **整屏 / 单窗口截图**，UI Automation 控件树一键展开
- **`cua_element_at`**：这个像素上是什么控件？点查即答
- **`cua_wait_for`**：等窗口出现、等文字渲染、等画面稳定——一次调用替代几十轮截图轮询，超时不是错误，会告诉你*为什么*没等到

### 🖱 控制——两种手感，一个协议

- **Fast 模式**：程序化直发，坐标精确到像素，适合批量操作
- **Human 模式**：相对移动 + 可中断的拟人节奏键入，每个字符都是真实击键——给需要"像人一样操作"的场景
- 每个动作独立声明模式，同一次会话里可以混用

### 🛡 安全模型

- **租约 + 切断**：每个输入动作必须携带最新租约；切断后旧租约作废，陈旧命令被拒之门外
- **子会话守卫**：helper 只在隔离会话里干活，在主桌面运行会直接拒绝
- **Fail-closed**：版本不匹配的 host 收到看不懂的命令时回答错误，绝不猜测着执行
- **每动作 Schema 校验**：越界坐标、错误类型、多余字段在进入系统前就被挡下

### 🧭 指针标记——AI 在看哪里，一眼可知

小窗内悬浮一枚霓虹幽灵箭头（青色描边 + 光晕），热点处的品红圆环持续脉冲——Agent 的每一次移动都被标记；缩放小窗时它实时跟随内容区重新定位。点击穿透：它从不挡你的操作。

## 🧰 十五个 MCP 工具

| 分组 | 工具 | 作用 |
|---|---|---|
| 观察 | `cua_status` `cua_windows` `cua_screenshot` `cua_window_shot` `cua_tree` | 状态 / 窗口列表 / 整屏截图 / 单窗截图 / 控件树 |
| 观察 | `cua_element_at` `cua_wait_for` | 点查控件 / 条件等待（一次调用，替代轮询） |
| 输入 | `cua_click` `cua_move` `cua_type` `cua_key` `cua_scroll` `cua_drag` | 点击 / 移动 / 打字 / 按键 / 滚轮 / 拖拽（每动作可选 Fast 或 Human） |
| 生命周期 | `cua_up` `cua_down` | 启动 / 停止小窗（幂等）。harness 退出时小窗自动随之关闭；子会话保持登录，下次 `cua_up` 直接回连 |

- 启动期间，`cua_status` 在建立连接或检查登录状态时返回 `connecting`。需要处理 Windows 登录时返回 `wait_auth_login`。
- `cua_tree` 找不到指定标题时返回 `window_not_found`。控件树不完整时可能返回 `truncated: true`，无法读取边界的节点会省略 `x`、`y`、`w` 和 `h`。
- 如果 `cua_window_shot` 返回 `capture_failed`，可用 `cua_screenshot` 查看可见桌面。
- `cua_wait_for` 的 `kind: "window"` 匹配顶层窗口标题。可用 `cua_screenshot` 确认 Windows 开始菜单已打开。普通等待超时返回 `reason: "timeout"`。

## 🚀 接入你的 Agent

### 1. 下载安装件

到 [Releases](../../releases) 下载最新构建：

| 文件 | 角色 |
|---|---|
| `omo-pip-mcp3.exe` | **MCP 桥**——你的客户端要接的就是它（stdio） |
| `omo-pip-keep.exe` | 小窗本体（RDP 视图 + 切断按钮 + 指针标记） |
| `omo-pip-uia.exe` | 子会话内的 UIA 工人（无窗口运行） |
| `omo-pip-enable.exe` | 一次性启用器——授予 Windows 子会话权限（管理员）；由小窗的"启用"按钮拉起 |
| `omo-pip-marker.exe` | 会话静音器（无窗口运行）——host 启动时拉起，阻止自启应用在全新子会话里弹窗 |

### 2. 部署

把五个 exe 放在同一目录下的 Windows 主机上（需 Windows 10/11 专业版及以上——家庭版没有子会话所需的 RDP 主机能力）。首跑：在小窗里点**启用**并允许一次 UAC，再点**连接**。如果子会话需要登录，小窗会在几秒后弹出自己的密码框——RDP 视图里的 Windows 登录界面是原生控件，Agent 既看不见也操作不了，所以由小窗自己收集密码并直接交给 RDP 客户端；密码只用于这一次连接，不会保存。全新子会话不会弹自启噪音（IM 应用等）；登录触发型计划任务仍会运行。

### 3. 注册 MCP 服务器（每个harness不一样，建议让你的agent自己处理配置）

在你的客户端（opencode / Claude Desktop / 任何支持 stdio MCP 的宿主）配置里加入：

```json
{
  "mcpServers": {
    "oh-my-computer-use": {
      "command": "C:\\oh-my-computer-use\\omo-pip-mcp3.exe"
    }
  }
}
```

### 4. 让 Agent 干活

客户端重连后，Agent 会看到 15 个 `cua_*` 工具。让它 `cua_up` 启动小窗，然后：

> 「截图看看桌面」→「等到记事本出现」→「在 (960,540) 点一下」

## 🏗 工作原理

三个进程，一条串行管道，职责互不越界：

```
你的 MCP 客户端（opencode 等）
   │ stdio · 15 工具 · JSON-RPC
   ▼
┌─────────────────┐     named pipe     ┌─────────────────┐     named pipe     ┌─────────────────┐
│  桥 omo-mcp3    │ ─────────────────▶ │  host 小窗      │ ─────────────────▶ │  helper         │
│  校验 · 路由 ·  │                    │  RDP 视图 ·     │                    │  UIA 观察 ·     │
│  租约 · 模式    │                    │  切断按钮 · 标记│                    │  子会话守卫     │
└─────────────────┘                    └─────────────────┘                    └─────────────────┘
                                              ▲
                                    只在隔离的子会话里工作
                                    主桌面永远不在它的射程内
```

- **桥**（`omo-pip-mcp3.exe`）：MCP 边界。每个动作先过 schema 校验与模式路由，不认识的命令回答错误而不是猜
- **host**（`omo-pip-keep.exe`）：置顶小窗本体。RDP 视图渲染子会话桌面，切断按钮、输入盾、指针标记都住在这里
- **helper**（`omo-pip-uia.exe`）：只存在于子会话中的无状态工人，负责 UIA 观察与截图，带会话守卫

更完整的图文版见 [docs/architecture.svg](docs/architecture.svg)。

## 🧪 测试

开发过程中由一套内部边界测试网守护：每工具 schema 与字段白名单、MCP 桥边界与新旧 host 兼容、host 门控、指针几何、条件等待时序、发布 schema 对 jsonschema draft-7/2020-12 双档验证，另有 mutation 反证与子会话实机探针。测试工具未随本仓库发布。

## 📦 从源码构建

在 Windows 上，从仓库根目录打开 PowerShell 并运行以下命令。脚本使用 64 位 .NET Framework 编译器，将五个可执行文件写入 `dist/`。运行时请将这些文件放在同一目录。

```powershell
./scripts/build.ps1
```

| 产物 | 源文件 |
|---|---|
| `omo-pip-mcp3.exe` | `pip-mcp.cs` + `mode-contract.cs` |
| `omo-pip-keep.exe` | `pip-host.cs` 等 15 个源文件（winexe，引用 WinForms/Drawing） |
| `omo-pip-uia.exe` | `pip-uia.cs` + `session-identity.cs`（winexe，无窗口；引用 UIAutomationClient/Types + WindowsBase） |
| `omo-pip-enable.exe` | `enable-child.cs`（单文件，无额外引用） |
| `omo-pip-marker.exe` | `pip-marker.cs`（winexe，无窗口；单文件，无额外引用） |

[发布工作流](.github/workflows/release.yml)使用同一份[构建脚本](scripts/build.ps1)。

## 📁 仓库布局

```
omo-pip/             Windows 宿主、MCP 桥和辅助程序的源码
docs/                架构图及可打印的 HTML 页面
scripts/             本地构建和发布工作流共用的 PowerShell 脚本
tools/diagnostics/   独立的 Windows 诊断工具
tools/experimental/  实验性原生启动代码
.github/workflows/   GitHub Actions 发布工作流
dist/                自动生成的本地构建产物
```

## 📄 License

[MIT](LICENSE)
