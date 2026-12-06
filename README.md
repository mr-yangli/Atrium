# Atrium

.NET 11 的模块化单体框架：一个进程里按业务模块分房间，模块装配、多租户隔离、权限、身份、审计、缓存、设置与数据迁移各自成包、可单独取用。名字取自建筑里的中庭——多个房间围绕同一片共享空间，屋顶只有一个。

MIT 协议。设计文档见 [`docs/architecture.md`](docs/architecture.md)，测试口径见 [`docs/testing.md`](docs/testing.md)，剩余条目见 [`docs/todo.md`](docs/todo.md)。

## 适合什么

- 单体重写或单体演进，但要求模块边界是**编译期与部署期都真实存在**的，而不只是文件夹。
- 一套代码同时服务多租户：租户既可以是共享库里的一个 `TenantId` 列，也可以是每租户一座独立数据库。
- 已经决定不用 EF Core，而用链式/源生成风格的 ORM（本框架的持久层建在 [QuickSql](https://github.com/mr-yangli/QuickSql) 之上，缓存建在 [Quick.Redis](https://github.com/mr-yangli/QuickRedis) 之上）。
- 需要能查、能追溯、能脱敏的业务审计，而不是把审计当成诊断日志的别名。

不需要 Web 的场合：`Atrium.Core`、`Atrium.Data`、`Atrium.Uow`、`Atrium.Settings` 等都能在作业/消息宿主里单独用，`Atrium.AspNetCore.*` 才是 HTTP 侧。

## 安装

```bash
dotnet add package QuickAtrium.Core
dotnet add package QuickAtrium.AspNetCore
dotnet add package QuickAtrium.Identity
dotnet add package QuickAtrium.QuickSql          # 持久层约定与工作单元
dotnet add package QuickAtrium.AuditLogging
dotnet add package QuickAtrium.Settings.QuickSql
dotnet add package QuickAtrium.Caching.QuickRedis # 缓存 provider：由宿主选择
dotnet add package QuickSql.Providers.Postgre     # 数据库驱动由应用侧自装
```

包名前缀是 `QuickAtrium.*`，代码里的命名空间仍是 `Atrium.*`（照旧写 `using Atrium.Identity;`）：
nuget.org 预留了 `Atrium.*` 这批包 ID（推送得到 409 “The package ID is reserved”，站上并不存在同名包，也不是别人占用），
于是包名落回本家族已验证可用的 `Quick` 前缀，源码与 API 一字不改。

## 快速上手

一个根模块声明它组合哪些能力，`AddAtriumApplication<T>` 负责按依赖顺序执行配置阶段：

```csharp
[DependsOn(
    typeof(AtriumAspNetCoreModule),
    typeof(AtriumIdentityModule),
    typeof(AtriumMultiTenancyModule),
    typeof(AtriumAuthorizationModule),
    typeof(AtriumAuditLoggingModule),
    typeof(AtriumSettingsQuickSqlModule))]
public sealed class ShopHostModule : AtriumModule;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddAtriumApplication<ShopHostModule>();
builder.Services.AddAtriumQuickSqlOrm(DbKind.PostgreSQL, connectionString, options =>
{
    options.SchemaSync = SchemaSyncPolicy.None;   // 生产库不在请求启动路径上自动改结构
    options.WorkerId = configuration.GetValue<int>("Snowflake:WorkerId");
});
builder.Services.AddAtriumRedisCache(configuration["Redis:Endpoint"]); // 缓存 provider 由宿主接入
builder.Services.AddControllers().AddAtriumJsonOptions();

var app = builder.Build();

app.UseRouting();
app.UseAuthentication();
app.UseAtriumTenantResolution();
app.UseAuthorization();
app.UseAtriumAuditLogging();
app.UseAtriumIdempotency();
app.UseAtriumExceptionHandler();
app.MapControllers();
app.Run();
```

模块作者不需要写一串 `AddScoped`。`AddAtriumApplication` 在模块配置阶段之后扫描根模块程序集的引用闭包，按三条约定登记：契约上带 `[AtriumCollectionContract]` 的收集合服务（权限 provider、租户解析贡献者、种子贡献者、schema 贡献者等）；`I` + 实现名精确匹配的注册为单服务；派生自 `AtriumDbContext` 的注册自己。生命周期与顺序的例外写在类上（`[AtriumRegisterServices]`），宿主或模块的手写注册始终优先，歧义在组合期抛而不是等运行期赌顺序。

可运行的离线 quick-start 见 [`src/Atrium.Sample`](src/Atrium.Sample/README.md)：不接数据库和 Redis，`dotnet run` 即可验证模块组合、`UseAtriumPipeline()`、统一 envelope 与 Options 启动校验。

## 能力一览

| 包 | 负责什么 |
| --- | --- |
| `Atrium.Core` | 模块图与生命周期、Options 启动校验、`AtriumResult`/`AtriumError`、约定注册扫描 |
| `Atrium.Security` | 当前用户抽象、显式执行主体、correlation id |
| `Atrium.Data` | 实体审计列、软删除、数据种子契约与运行器 |
| `Atrium.Uow` | 显式工作单元契约，含 pre/post commit 相位 |
| `Atrium.QuickSql` | scoped ORM 装配、强制租户过滤、写侧租户守卫、审计列落写、`AtriumDbMigrator` |
| `Atrium.MultiTenancy[.Abstractions]` | 租户解析贡献者链与 fail-closed 解析 |
| `Atrium.Authorization[.Abstractions]` | 权限目录、值 provider、按主体的代次化缓存与失效、资源级授权 |
| `Atrium.Identity` | 用户/角色/授予/refresh token：PBKDF2-SHA256 可升级散列、锁定与禁用、轮换带并发令牌 |
| `Atrium.Authentication.Jwt` | 签发与 Bearer 校验（`kid` 轮换、锁死 HS256）、登录/刷新/登出端点 |
| `Atrium.Caching[.QuickRedis]` | provider 中立的缓存契约（键管理/Hash/Set/ZSet）与其 QuickRedis 实现 |
| `Atrium.Settings[.QuickSql]` | 声明式设置与覆盖链：用户 → 租户 → 主机 → 部署配置 → 默认，敏感项不回显 |
| `Atrium.AuditLogging` | 四类审计记录（操作/动作/变更/错误）、按名脱敏、与业务同事务提交 |
| `Atrium.EventBus.[Abstractions|Local]` | 领域事件与工作单元相位绑定 |
| `Atrium.Idempotency[.QuickSql]` | `Idempotency-Key` 存储契约与同事务提交的 QuickSql 实现 |
| `Atrium.AspNetCore[.Crypto|.Scalar]` | 统一 envelope、全局异常处理、幂等/载荷保护中间件、OpenAPI 与 Scalar |
| `Atrium.Generators` | 编译期动态 API endpoint 生成、每模块数据库上下文 |
| `Atrium.Validation` / `Atrium.ObjectMapping[.Mapperly]` | DataAnnotations 与自定义校验器；显式映射契约与源生成映射 |

## 已知的边界

以下不是"没做完就藏着"，而是明确写下来的当前口径，细节见设计文档对应章节：

- 注册只有反射式约定扫描这一条路径。AOT/裁剪是**预留 profile**：v1 不要求，也不作支持声明；启用时需连同源生成清单、跨程序集聚合与 publish 冒烟一起落地（§12.2）。
- 结构同步只对齐实体契约；**需要脚本的变更走 `AddAtriumSqlMigrations`**：嵌入资源版本化脚本 + 校验和，按目标库记录与重跑（§5.4）。MySQL 的 DDL 隐式提交，那条库上的脚本必须写成可重复执行。
- 角色成员关系经 access token 声明进入权限判定，因此移除角色的最迟生效窗口是 access token 寿命；权限缓存另有代次化失效，但两者是独立的闸（§8）。
- 每租户独立数据库：保留轮已覆盖自带库的租户（一次通过逐个库删除），迁移入口的真多库连接选择仍只有水合与 fail-closed 断言。
- 管线由 `UseAtriumPipeline()` 一行组合，含转发头与相关性两步。转发头默认不开且必须点名代理——不点名就等于全信，限流与匿名幂等分区会被调用方自选（§6.2.1）。
- **请求大小上限交给服务器**，不做中间件：413 在管线之前由传输层抛出，再包一层只会和 Kestrel 的配置互相抵消；端点级例外用 `[RequestSizeLimit]`/`[DisableRequestSizeLimit]`。
- 模块只替换自己登记过的占位实现（`TryAddFrameworkDefault`/`ReplaceFrameworkDefault`）：宿主显式注册的 `ICurrentUser`、`IPermissionGrantStore`、`ITenantMemberValidator` 不会被框架盖掉（§3.4）。
- 生成的端点默认进工作单元；隔离级别默认 `Unspecified`，因为命名级别是要求而不是提示——存储不支持时直接拒绝开事务（§9.3）。
- 数据保留：清理默认开启，但只删确定是垃圾的两类；审计日志除非显式设 `AuditLogRetention` 否则一条不删。多副本靠 `AtriumRetentionLease` 租约轮流跑，不是每副本各扫一遍（§11.7）。
- 默认仓储按 ABP 口径自动发布（注入 `IRepository<TEntity, TKey>` 即可用），但形状属于 QuickSql：排序传字符串、没有 `includeDetails`、没有 object 键别名、不提供硬删（§5.4）。
- 审计日志的删除只发生在本应用设了保留期的那些行上；`IAtriumAuditLogWriter` 之外没有第二套写入口（§11.1.1）。
- 跨租户数据访问只有 `IAtriumCrossTenantScope.RunAsync` 会挂起租户过滤与写闸，它会写一条 warning 级日志；`RunForTenantAsync` 保持隔离。
- MySQL 等默认排序规则大小写不敏感，设置名与种子名靠声明期的不区分大小写查重兜底，而不是依赖库的排序规则。

## 构建与测试

```bash
dotnet build Atrium.slnx -c Release
dotnet test tests/Atrium.Core.Tests/Atrium.Core.Tests.csproj
```

测试是离线可跑的：SQLite 用临时库自建自删。需要真 Redis 的用例（跨实例权限失效、Hash/Set/ZSet 语义）在连不上靶时自动跳过，配置见 [`docs/testing.md`](docs/testing.md)。

## 许可

MIT，见 [LICENSE](LICENSE)。
