# 排查 WinUI 启动与退出异常

正常运行时，Performix 只在内存中更新当前阶段。出现托管异常时，应用目录内的 `crash.log` 会记录 `stage`。原生进程快速失败时可能来不及触发托管异常处理程序。

## 记录启动阶段

从托盘退出已有实例，在可写目录中打开 PowerShell，执行以下命令。

```powershell
.\Performix.exe --crashdiag --update-no-auto
```

程序会在可执行文件旁重新创建 `crashdiag.log`。日志包含进程号、时间、启动阶段和最多 400 条去重后的托管首次异常。下次带 `--crashdiag` 启动前，请先保存需要的记录。普通启动不写这份诊断日志。

| 最后阶段 | 可优先检查的范围 |
|---|---|
| `app.initialize`、`app.initialized` | XAML 资源与应用初始化 |
| `launch`、`secondary.signal`、`primary.initialize` | 命令行、单实例唤醒、服务准备 |
| `shell.create`、`shell.tray`、`shell.activate` | 窗口构造、托盘初始化或窗口显示 |
| `hotkeys.start`、`mcp.start`、`running` | 热键、MCP、完成主启动流程 |
| `exit.deferred`、`shutdown`、`exit` | 提前退出、释放后台服务、退出消息循环 |

最后一行可以帮助缩小范围。诊断写入遇到锁竞争会丢弃记录，后台操作也可能跨越多个阶段，因此不能据此直接认定根因。

## 可选的原生小型转储

需要复现原生异常时，可使用微软 [Sysinternals ProcDump](https://learn.microsoft.com/sysinternals/downloads/procdump)。请使用可信的本地程序副本，先完成工具本身的许可确认。以下命令在仓库根目录执行，请按实际路径调整。

```powershell
.\scripts\trace-native-startup.ps1 -AppPath 'G:\Performix\Performix.exe' -ProcDumpPath 'G:\Tools\procdump64.exe'
```

脚本只监视本次启动。在未处理异常时请求一份小型转储，默认保存在仓库的 `outputs\native-crash`，可通过 `-OutputDirectory` 指定其他目录。脚本不会修改 WER 设置或安装系统级调试器。程序会按日常流程初始化硬件并加载用户设置，本次启动停用自动更新。需要结束观察时可从托盘退出应用。

转储可能包含栈内存、路径和用户数据。请在本地使用 WinDbg 检查异常码、故障线程与调用栈，避免直接公开转储和完整日志。完成分析后清理不再需要的诊断文件。
