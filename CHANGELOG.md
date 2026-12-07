# 变更记录

版本号只在 `Directory.Build.props` 的 `<Version>` 上定义，本文件顶部小节必须与它一致；`MotteReleaseConsistencyTests` 在三处任一漂移时直接判红（props 版本、本节标题、`PackageReleaseNotes` 里写的版本）。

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
