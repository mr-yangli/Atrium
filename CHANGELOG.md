# 变更记录

版本号只在 `Directory.Build.props` 的 `<Version>` 上定义，本文件顶部小节必须与它一致；`MotteReleaseConsistencyTests` 在三处任一漂移时直接判红（props 版本、本节标题、`PackageReleaseNotes` 里写的版本）。

## 1.1.0

**尚未上架**（本节先落地代码变更，nuget.org 的推送与 1.0.0 那二十七颗的替换另走一遍发布口径，见 docs/architecture.md §4.2）。这一版是 1.0.0 之后第一轮全量代码审查的落地集，按模块分组；带 **升级影响** 的条目请逐条读。

- **身份**：**升级影响**——口令猜错时不再返回 `Identity.LockedOut`/`Identity.Disabled`（423/403），一律 `Identity.InvalidCredentials`（401）。原先这两条分支在验密之前返回，一个错误口令就能按状态码与耗时确认账号存在，与 `IMotteUserManager` 自己承诺的契约相反；现在账号状态只回答给已经证明口令的人。锁定中的账号不再累计失败数，且锁定窗口过期后计数清零（否则阈值永久挂着，每窗口一次猜测即可无限重锁，而这两个端点刻意不做限流）。**升级影响**——`Motte:Identity:PasswordSaltSize` 的有效范围从 8..64 收到 **16..48**，越界改为**启动即拒**：下限是随机串生成器的入口校验，上限是 `SecurityStamp`/`ConcurrencyStamp` 两列 64 字符装得下的最大 base64url 输入，原范围要到创建第一个账号时才炸。`LogoutAsync` 只吊销 presented token（旧注释宣称会轮换 security stamp，实际不会，也不会替你把别的设备下线）。
- **授权**：**升级影响**——有效权限缓存的键状态段改为「租户 epoch ⊕ 主体 generation」，新增每主体计数器 `authz:gen:u{主体}`：跨租户/宿主作用域撤销一个主体时，它在别的租户里已开始的在途求值不再能把旧授予写回读者仍在用的键。代价是每次鉴权首次求值多读一颗哈希字段；升级后旧条目不再被命中，随 TTL 自然消失。`IMottePermissionCache` 新增 `GetStateAsync`（带默认实现，第三方实现照旧编译）；`MottePermissionCache` 不再需要可选的 `ICurrentTenant` 构造参数。已认证但**没有 subject 声明**的令牌不再进共享缓存（原先会落进匿名键，把它的授予借给同租户的匿名请求），改为不做缓存的求值。`MotteExecutionScope` 新增把 `IServiceProvider` 递给 action 的重载——独立库的路由在作用域建 ORM 时定下来，旧重载仍跑在调用方自己的 scope 与边界里。
- **HTTP 管线**：错误 envelope 不再丢 `X-Correlation-Id`（ASP.NET Core 的异常处理中间件在进入框架处理器之前就重置了响应，所以该值从环境 provider 现取）；转发头**只信点名的代理**，不再保留框架默认的环回信任清单（此前环回上的进程即可伪造 `X-Forwarded-For`，而限流分区、匿名幂等分区、审计 `RemoteIp` 都以它为准）。
- **幂等**：**升级影响**——端点最终返回 5xx 时不再把这次故障存成 24 小时可重放的答复，也不再提交它之前的业务写；失败请求交还 key 的时机移到边界结算之后（此前那条 DELETE 在将回滚的事务里，等于没删，key 会白占到租约到期）；响应超限后重复同一 key 现在得到真实的 500 而不是 409。中间件自己开边界时开始读取端点声明的 `Motte:HttpApi` 约定与 `[MotteUnitOfWork]`（此前一律用默认选项）。
- **审计与源生成**：**升级影响**——标在应用服务契约/方法上的 `[DisableMotteAuditing]` 现在真正生效（生成器此前不转发这颗特性，被点名排除的端点照记参数与响应体），该特性因此新增 `Interface` 目标；作业路径不再在一次提交里写出两条审计根行；文本截断不再把代理对劈成半个字符。
- **数据访问**：**升级影响**——默认仓储的 `UpdateAsync` 改为只写调用方真正改过的列（此前对已跟踪实例调 `Update` 把每列标脏，另一个作用域改过的列会被旧值盖回，且没有并发列可报错），审计变更行随之从整行降到按列；`MotteDbMigrator` 的结构同步按迁移目标各跑一遍（独立库租户此前根本不会建表）；SQL migration 的 contributor 名与版本越界改为**启动即拒**而不是截断落库（落库值与比对值不一致会让历史永久卡死）；保留租约表的字符串主键补 `QuickColumn(Length = 64)`，与同族其余三张表一致（MySQL 此前会拒建）；迁移脚本里的块注释改为替换成一个空格而非删成零宽（`SELECT/*c*/1` 此前会被焊成 `SELECT1`）；嵌入资源迁移目录名不再要求前面有点（空根命名空间下整批脚本此前被静默跳过）。
- **事件与设置**：提交后处理器抛出不再吞掉同批其余事件（提交前的仍然中止提交）；**升级影响**——设置缓存键改名在前的形状，且 `IsSensitive` 的定义一律不进共享缓存，宿主级设置的改动现在会失效所有落穿读到它的租户/主体键。
- **仓库**：补 `.gitattributes`（`* text=auto eol=lf`，与 QuickNet 其余八个仓同一条款）。
- **测试册**：414 用例（1.0.0 时 401），新增项逐条对应上面的行为；活靶口径见 docs/testing.md。

## 1.0.0

首发，2026-12-08 上架 nuget.org（二十七颗 `Motte.*`，颗数以 `src/*/*.csproj` 中可打包者为准；`Motte.Generators` 计入，`Motte.Sample` 与测试册不计）。目标框架 net11.0，`LangVersion=preview` 且默认开 `runtime-async=on`。

- **模块系统**：`[DependsOn]` 依赖图 + 循环检测、`AddMotteApplication<TRoot>` 按阶段执行（`PreConfigureServices` / `ConfigureServices` / `PostConfigureServices` / 应用初始化与关闭三段异步钩子）。注册只有一条路径——约定扫描（集合契约 `[MotteCollectionContract]`、`I`+实现名精确匹配、`MotteDbContext` 派生自注册），先写的显式注册始终优先，歧义在组合期抛而不是等运行期赌顺序；扫描结果作为 `MotteConventionReport` 供启动诊断。
- **持久层（`Motte.QuickSql`）**：scoped ORM 装配、按会话的 `MotteDbContext`、强制租户过滤与写侧租户守卫、软删改写、审计列落写、变更集交给 `IMotteEntityChangeSink`。`MotteDbMigrator.RunAsync` = 结构同步 → 版本化 SQL 脚本 → 数据种子，一次一个贡献者一个 scope/工作单元，中断后从失败处续跑。
- **默认仓储（ABP 口径，形状属于 QuickSql）**：`IRepository<TEntity, TKey>` / `IReadOnlyRepository` / `IBasicRepository` 由扫描后扩展点按 `DbSet` 自动发布，TryAdd 语义；`IRepository<TEntity>` 是不带键的单泛型别名（不采 ABP 的 object 键形式）。排序传字符串、无 `includeDetails`、不开放硬删。
- **多租户**：解析贡献者链与 fail-closed 解析、共享库与每租户独立库两种路由、`IMotteCrossTenantScope` 显式受控的跨租户执行（用途必填、写 warning 日志、拒绝重入）。
- **身份与授权**：用户/角色/授予/refresh token（PBKDF2-SHA256 散列内嵌版本与迭代数、锁定与禁用、`SecurityStamp` 轮换、family 重放撤销）、账号不存在也走等量散列以防枚举；权限目录 + 值 provider + 按主体的代次化缓存与失效 + 资源级授权。
- **JWT**：签发与 Bearer 校验，`kid` 轮换（多密钥并存、有且仅有一个 active、HS256 锁算法、密钥解码后 ≥32 字节），生成的 login/refresh/logout 端点与 OpenAPI security scheme。
- **HTTP API 源生成（`Motte.Generators`）**：应用服务接口派生 `IApplicationService` 即编译期生成 Minimal API endpoint，路由/幂等/限流/载荷保护/操作元数据用属性表达，`[Authorize]` 沿接口继承；不支持的签名给编译诊断而不是静默回退反射。
- **横切**：统一 envelope 与全局异常处理、相关性 id 与转发头（默认不信任任何代理，必须点名）、`Idempotency-Key` 幂等（记录与业务写同事务提交）、请求/响应载荷加解密、provider 中立缓存契约与 QuickRedis 实现、声明式设置与五级覆盖链（用户→租户→主机→部署配置→默认，敏感项不回显）。
- **审计**：四类记录（操作/动作/变更/错误）、按名脱敏、`[DisableMotteAuditing]`、与业务同事务提交；写失败默认冒出来（与 ABP 相反）。
- **数据保留**：默认只删确定是垃圾的两类（已完成幂等记录、失效 refresh token），审计除非显式设 `AuditLogRetention` 否则一条不删；多副本靠 `MotteRetentionLease` 租约轮流跑。
- **可运行的离线 quick-start**：`src/Motte.Sample`，不接数据库与 Redis，`dotnet run` 即起。

本版明确的边界：AOT/裁剪是**预留 profile**，v1 不要求也不作支持声明，只有反射式扫描这一条注册路径受支持；每租户独立库的迁移入口只覆盖到水合与 fail-closed 断言；实体主键依赖外部包 `QuickId`（11.0.0 同日单独上架），表名 `MotteGrant` 是为绕开 MySQL 索引名 64 上限的短名，等带上 `IndexNaming` 的 QuickSql 发布后才回退。发包口径与实测教训见 [docs/architecture.md](docs/architecture.md) §4.2，配置项对照见 [docs/configuration.md](docs/configuration.md)。
