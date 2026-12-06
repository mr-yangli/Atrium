# 测试册运行口径

> 本仓的测试册是 xUnit v3 + Microsoft.Testing.Platform（与 QuickRedis、QuickSql 同口径），不是旧的 VSTest。

## 怎么跑

```bash
dotnet test Atrium.slnx                                   # 还原 + 构建 + 运行
dotnet build Atrium.slnx -c Release && ./tests/Atrium.Core.Tests/bin/Release/net11.0/Atrium.Core.Tests.exe
```

根目录 `global.json` 里的 `test.runner = Microsoft.Testing.Platform` 是 `dotnet test` 能走 MTP 的开关；
去掉它就会退回 `.NET 10+ SDK` 已不再支持的 VSTest 路径并报硬错。

直接跑可执行文件时用**单横线**过滤参数（`--filter-class` 会被拒）：

```bash
./tests/Atrium.Core.Tests/bin/Debug/net11.0/Atrium.Core.Tests.exe -method "*AtriumRedisCachingTests*"
./tests/Atrium.Core.Tests/bin/Debug/net11.0/Atrium.Core.Tests.exe -class "*AtriumTenantResolutionTests"
```

## 真靶与环境变量

册子里有些断言必须打真库，靶不在时应**报 skip**，不能静默通过；skip 数要如实计入结论。

| 靶 | 环境变量 | 默认 | 说明 |
|---|---|---|---|
| SQLite | 无 | 系统临时目录下的一次性库 | 用例自建自删，覆盖租户隔离、幂等、UoW、Identity 写路径 |
| Redis | `ATRIUM_REDIS_CONNECTION` | `127.0.0.1:6379,defaultDatabase=13` | 只用 13 号库自己的前缀命名空间，`ClearAsync` 不执行 FLUSHDB |

本机 Redis 需要以 `--save ""` 启动：Windows 版在内存吃紧时 BGSAVE 失败会让服务进入 `-MISCONF` 拒写状态，
表现为缓存用例莫名报错而不是靶的问题。

## 过滤器要写全名

## 跨 Provider 活靶（默认关）

`AtriumLiveDbTests` 只在 `ATRIUM_LIVE_DB=1` 时参与运行；连接串按"环境变量 `ATRIUM_<PROVIDER>_CONNECTION` → 本仓根 `atrium-test.<provider>.connection.local.txt` → 兄弟仓 `../sql/quicksql-test.<provider>.connection.local.txt`"顺序取，`*.connection.local.txt` 已在 `.gitignore` 里。测试只用独立的 `atrium_it` 库（自己 `CREATE DATABASE`，无权限则跳过），不会写共用库。

```bash
ATRIUM_LIVE_DB=1 ./tests/Atrium.Core.Tests/bin/Release/net11.0/Atrium.Core.Tests.exe -class Atrium.Core.Tests.AtriumLiveDbTests
```

`-class` / `-method` 匹配的是**完整类型名**：`-class AtriumAuditLoggingTests` 不会命中任何用例，运行器只打印
`Starting:` 后以 `Total: 0` 结束，看起来像挂死。正确写法是 `-class Atrium.Core.Tests.AtriumAuditLoggingTests`，
`-method` 还要带方法名。真挂死与"没匹配到"用 CPU 区分：卡住的进程若持续吃 CPU 是自旋，`CPU` 增量为 0 且线程
数不变是阻塞（用 `Get-Process` 两次采样即可判断，再决定要不要上 `dotnet-stack`）。


## 分析器口径

`tests/Directory.Build.props` 关掉 `xUnit1051`（要求每个可接受 CancellationToken 的调用都显式传
`TestContext.Current.CancellationToken`）与 AOT/裁剪分析器，并沿用仓库根的 `TreatWarningsAsErrors`。
理由：测试册不发布、不是 AOT 目标；而 1051 会波及 `HttpClient.GetAsync`、`JsonDocument.ParseAsync`
这类 BCL 调用，逐处传 token 只会淹没断言。兄弟仓的测试册用同一条 NoWarn。
