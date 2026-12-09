# Motte 配置参考

这一册只写**代码里真实存在**的节名、键名、默认值与越界后果，来源是各 `*Options.cs` 与模块的 `context.Bind<T>()` 调用点。改了选项而没改这册，就算没改完。

## 通则

- **节名由类型名推导**：`MotteJwtOptions` 读 `Motte:Jwt`，`MotteRetentionOptions` 读 `Motte:Retention`（规则在 `MotteOptionsServiceCollectionExtensions.InferSectionName`：去掉 `Options` 后缀，以 `Motte` 开头的换成 `Motte:` 分组，其余按原名当根节）。少数模块自带 `SectionName` 常量覆盖推导，下表按实际生效的节名列出。
- **绑定点就是"能不能用 appsettings 配"的唯一判据**：只有模块在自己 `ConfigureServices` 里调了 `context.Bind<T>()` 的选项，才会从配置读；没绑的只能代码配（见最后一节）。
- **代码后写赢**：绑定发生在模块配置阶段，宿主或模块随后调 `services.Configure<T>(...)` 的回调在 binder 之后运行，所以显式代码始终覆盖 appsettings。
- **越界即启动失败**：全部绑定都带 `ValidateOnStart()`，配错是启动时抛并指名哪个键越界，不是等第一个请求踩。
- 复合对象按嵌套写，例如 `Motte:AspNetCore:ForwardedHeaders:Enabled`。TimeSpan 写成 `"00:05:00"` 或 `"00.00:05:00"` 这类字符串即可绑定。

## 模块自动绑定的节

| 节 | 类型 | 归属包 |
| --- | --- | --- |
| `Motte:AspNetCore` | `MotteAspNetCoreOptions` | `Motte.AspNetCore` |
| `Motte:HttpApi` | `MotteHttpApiOptions` | `Motte.AspNetCore` |
| `Motte:QuickSql` | `MotteQuickSqlOptions` | `Motte.QuickSql` |
| `Motte:Retention` | `MotteRetentionOptions` | `Motte.QuickSql` |
| `Motte:Identity` | `MotteIdentityOptions` | `Motte.Identity` |
| `Motte:Jwt` | `MotteJwtOptions` | `Motte.Authentication.Jwt` |
| `Motte:Authorization` | `MotteAuthorizationOptions` | `Motte.Authorization` |
| `Motte:AuditLogging` | `MotteAuditLoggingOptions` | `Motte.AuditLogging` |
| `Motte:MultiTenancy` | `MotteMultiTenancyOptions` | `Motte.MultiTenancy` |
| `Motte:Settings:Options` | `MotteSettingsOptions` | `Motte.Settings` |
| `Motte:Caching:Redis` | `MotteRedisCachingOptions` | `Motte.Caching.QuickRedis` |

`Motte:Settings:Options` 是显式覆盖推导的结果——`Motte:Settings` 那一层留给设置覆盖链的"部署级"取值，两者不能混用（见 §设置）。

## 只有宿主传了 IConfiguration 才绑定的节

`Motte:Idempotency`（`AddMotteIdempotency(configuration)`）与 `Motte:PayloadProtection`（`AddMottePayloadProtection(configuration)`）。这两处不绑模块自己的 `ConfigureServices`，因为开关本身是宿主调的；传了 `null` 配置就只认代码。重复调用不会把校验注册第二遍（用 `*OptionsAnchor` 挡），否则同一条错误会在启动日志里报两次。

## Motte:AspNetCore —— 管线开关

`UseRouting` `true`、`UseExceptionHandler` `true` 之外，其余全是 `bool?`：**留空 = 看依赖是否在场自动决定**，写 `false` 才是硬关。这是"可解析才算生效"那条规则的入口（§6.2.1），只引用不配库的宿主不会每请求 500。

| 键 | 默认 | 说明 |
| --- | --- | --- |
| `UseRouting` | `true` | 管线头部是否加端点路由 |
| `UseAuthentication` | `null` | 有默认认证 scheme 时才跑 |
| `UseTenantResolution` | `null` | 注册了租户解析贡献者时才跑 |
| `UseAuthorization` | `null` | 注册了授权服务时才跑 |
| `UseRateLimiter` | `null` | 宿主注册过 Motte 限流策略时才跑 |
| `UsePayloadProtection` | `null` | 有载荷密钥 provider 时才跑 |
| `UseAuditLogging` | `null` | 注册了审计写入器时才跑 |
| `UseIdempotency` | `null` | 注册了幂等存储时才跑 |
| `UseCorrelation` | `null` | 采纳并回写相关性 id |
| `UseOuterExceptionHandler` | `null` | 管线头部再开一层异常处理，默认不开 |
| `OpenApi` | `Development` | `MotteOpenApiMode`；只有 Development 档默认暴露文档与 Scalar |
| `ForwardedHeaders.Enabled` | `false` | 不点名代理就等于全信，客户端 IP 会变成调用方自选 |
| `ForwardedHeaders.TrustAnyProxy` | `false` | 只该出现在开发环境 |
| `ForwardedHeaders.TrustSchemeAndHost` | `false` | 是否连 `X-Forwarded-Proto`/`-Host` 一起采纳 |

## Motte:HttpApi —— 生成的端点

| 键 | 默认 | 说明 |
| --- | --- | --- |
| `UnitOfWorkEnabled` | `true` | 生成的端点默认进工作单元 |
| `TransactionBehavior` | `Auto` | 哪些端点开事务，默认只写操作 |
| `IsolationLevel` | `Unspecified` | 命名级别是要求而不是提示，存储不支持就直接拒开事务（§9.3） |

## Motte:QuickSql —— 数据访问

| 键 | 默认 | 说明 |
| --- | --- | --- |
| `DbKind` | `null` | 设了模块就自己装配 ORM；`ConnectionString`/`ConnectionStringName` 二选一 |
| `SchemaSync` | `null` | 留空沿用 QuickSql 自己的默认（不做结构同步） |
| `ForceSchemaSync` | `false` | 默认只在 Development 跑结构同步 |
| `CommandTimeoutSeconds` | `null` | ≤0 直接抛 |
| `ApplyTenantFilters` | `true` | 关掉就没有租户隔离了，只该在受控入口短暂关 |
| `ApplySoftDelete` | `true` | 删除改写成逻辑更新 |
| `ApplyAuditFields` | `true` | 审计列由框架落写 |
| `AuditEntityChanges` | `true` | 跟踪写入把变更集交给 `IMotteEntityChangeSink` |
| `RejectForeignTenantWrites` | `true` | 写入租户与上下文不一致时拒绝 |
| `WorkerId` | `null` | 雪花 worker id，**必须 0..1023**；留空按机器名+进程号派生并在启动日志写一次，多副本要么各自配、要么接受派生 |

## Motte:Retention —— 保留清理

| 键 | 默认 | 说明 |
| --- | --- | --- |
| `Enabled` | `true` | 内置节律开 |
| `Interval` | `1h` | 至少 1 分钟 |
| `StartupDelay` | `5m` | 首推迟后，避开启动风暴 |
| `BatchSize` | `1000` | **1..1000** |
| `MaxBatchesPerRun` | `100` | ≥1 |
| `IdempotencyGracePeriod` | `00:00:00` | 已完成记录过期后再留多久；`null` = 永久保留，负数抛 |
| `RefreshTokenGracePeriod` | `14d` | 停用后再留多久；`null` = 永久保留 |
| `AuditLogRetention` | `null` | **审计默认一条不删**；设了就必须 ≥1 天 |

## Motte:Identity

| 键 | 默认 | 说明 |
| --- | --- | --- |
| `PasswordMinLength` | `10` | >0 |
| `PasswordRequireDigit` / `…Uppercase` / `…Lowercase` | `true` | 三类字符要求 |
| `PasswordIterations` | `600000` | PBKDF2-SHA256 迭代数，**<1000 直接抛**；散列串内嵌迭代数，上调只影响下次改密 |
| `PasswordSaltSize` | `16` | **16..48** 字节——下限是 `RandomToken` 的入口校验，上限是 `SecurityStamp`/`ConcurrencyStamp` 那两列 64 字符能装下的 base64url 最大输入 |
| `PasswordKeySize` | `32` | **16..64** 字节 |
| `IsLockoutEnabled` | `true` | 连续失败锁账号 |
| `MaxFailedAccessAttempts` | `5` | >0；锁定窗口过期后计数清零，否则一次猜测就能永久锁死一个账号 |
| `LockoutDuration` | `15m` | >0 |
| `RefreshTokenLifetime` | `14d` | >0 |
| `RefreshTokenSize` | `32` | 熵字节数，**≥16** |
| `RevokeFamilyOnReuse` | `true` | 重放已兑换的 token 就撤销整族；关掉等于允许并发使用同一族 |

## Motte:Jwt

| 键 | 默认 | 说明 |
| --- | --- | --- |
| `Issuer` | `""` | 必填，精确比对 |
| `Audience` | `""` | 必填，精确比对 |
| `AccessTokenLifetime` | `5m` | **必须 ≤1h**：撤销走刷新而不是校验 |
| `ClockSkew` | `60s` | **必须 ≤5m** |
| `SigningKeys[]` | 空 | **空数组启动即抛**。元素字段：`KeyId`（必填且不得重复）、`Base64Secret`（**解码后 ≥32 字节**，HS256 的下限）、`IsActiveForSigning`（**有且只能有一个** active）、`NotBeforeUtc`/`ExpiresUtc`（`Expires` 早于 `NotBefore` 抛）。旧密钥留着只验不签就是靠这张表轮换的 |

密钥值属敏感项：从受保护配置（user-secrets、环境变量、密钥服务）进来，**不许进源码提交**。

## Motte:AuditLogging

`IsEnabled` `true`、`AlwaysRecordOnFailure` `true`、`CaptureRequestParameters` `true`、`IncludeExceptionType`/`IncludeExceptionMessage` `true`。默认关的是四件：`IsEnabledForSafeRequests`（**GET/HEAD/OPTIONS 默认不进审计**，失败仍记）、`CaptureResponses`（响应体什么都可能装）、`IncludeExceptionStackTrace`（栈里带路径与参数）、`IncludeExceptionData`。截断上限都有区间校验：`MaxValueLength` **16..1000**、`MaxResponseLength` **16..5120**（等于列宽）、`MaxExceptionMessageLength` **16..8192**。`ApplicationName` 让多个应用共用一张审计表时能分清是谁写的；`HideFailures` 默认 `false`——审计写失败要冒出来，这一条和 ABP 相反。

## 其余三节

| 键 | 默认 | 说明 |
| --- | --- | --- |
| `Motte:Authorization:CacheDuration` | `1m` | >0；授予变更另有代次化失效，两者独立 |
| `Motte:MultiTenancy:AllowClientTenantSelection` | `false` | 开了才允许 header/query 选租户 |
| `Motte:MultiTenancy:ResolveFromUserClaim` | `true` | 已认证主体的租户 claim 作为兜底 |
| `Motte:MultiTenancy:HeaderName` / `:QueryStringKey` | 内置名 | 候选租户来源 |
| `Motte:Settings:CacheDuration` | `30s` | 设置值改就是为了生效，别放大 |
| `Motte:Settings:ConfigurationPrefix` | `Motte:Settings` | 覆盖链"部署级"的前缀 |
| `Motte:Caching:Redis:ConnectionString` | `null` | 设了由模块自己建连接 |
| `Motte:Caching:Redis:KeyPrefix` | `null` | 空则回落成 `motte:<入口程序集名>:cache:`；容量与淘汰是服务端的事 |
| `Motte:Caching:Redis:ScanPageSize` | `500` | **10..10000** |
| `Motte:Caching:Redis:UseUnlink` | `true` | 开着走 UNLINK（释放在命令循环外，失效模式匹配到大集合时才重要）；服务端或集群代理拒绝时自动回退 DEL，关掉则直接用 DEL |
| `Motte:Idempotency:MaxRequestBodyBytes` | `1 MiB` | 参与摘要的最大请求体 |
| `Motte:Idempotency:MaxResponseBodyBytes` | `1 MiB` | 留存以便重放的最大响应体 |
| `Motte:Idempotency:InProgressLease` | `5m` | 未完成占位挡重试的时长，必须盖过最慢端点 |
| `Motte:Idempotency:RetentionPeriod` | `24h` | 已完成响应可重放多久 |
| `Motte:PayloadProtection:MaxPayloadBytes` | `1 MiB` | **1B..16 MiB** |
| `Motte:PayloadProtection:AllowedClockSkew` | `2m` | 时间戳容差兼重放窗口 |

## 代码专属，配置里写了也不读

- `MotteMigrationOptions`（`SyncSchema`/`RunSqlMigrations`/`SeedData`/`TenantTargets`/`SystemPrincipalName`）：DbMigrator 的运行参数，没有绑定调用点。
- `MotteUnitOfWorkOptions`（`IsTransactional`/`IsolationLevel`）：每个工作单元现场指定。
- `MottePasswordPolicy`、种子与 SQL 脚本历史、权限目录、管线贡献者顺序：都是代码声明式的，不存在对应节。
