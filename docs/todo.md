# Atrium 实施待办清单

按架构阶段跟踪功能实现进度。设计与工程约束见 [architecture.md](./architecture.md)；每项功能需按其中的代码审查、验证、注释和提交要求完成。

## 已完成

- [x] 建立 .NET 11 解决方案及 Core、Validation、ObjectMapping、ASP.NET Core 项目骨架。
- [x] 实现模块依赖图、依赖顺序及循环依赖检查。
- [x] 实现模块服务配置阶段、异步启动/关闭生命周期和 Host 托管。
- [x] 实现 `AddAtriumOptions<TOptions>`、默认 section 名推导、显式 section 覆盖和启动期校验。
- [x] 实现 `AtriumError` / `AtriumResult<T>` 基础结果契约。
- [x] 实现统一 HTTP envelope、应用结果映射和全局异常处理。
- [x] 实现显式强类型对象映射契约、scoped DI 注册及重复映射检测。
- [x] 新增 `Atrium.ObjectMapping.Mapperly`，生成 Mapperly 实现与按程序集命名的编译期注册扩展（`Add{Assembly}ObjectMappers()`，避免跨模块同名符号 CS0121）。
- [x] 启用 `runtime-async=on` 默认编译特性。
- [x] 测试册升级到 xUnit v3 + Microsoft.Testing.Platform（`global.json` 的 `test.runner` 开关、真靶缺失时报 skip、运行口径见 [testing.md](./testing.md)）。

## Phase 2 — HTTP API、映射、验证与 Scalar

- [x] 实现首版应用服务 API 源生成器、显式路由/参数绑定、统一响应和授权元数据；跨程序集 endpoint 聚合仍待完善。
- [x] 集成 Mapperly 对象映射源生成器及其编译期映射诊断。
- [x] 建立 DataAnnotations/自定义验证器抽象、执行服务和结构化 400 错误映射。
- [x] 将验证服务接入动态 API 生成管线，递归验证嵌套对象/集合并返回稳定成员路径。
- [x] 实现可选请求/响应载荷加解密及协议安全测试。
- [x] 实现模块化 OpenAPI 聚合和 Scalar UI。
- [x] 基于 ASP.NET Core 实现限流 policy、endpoint 幂等键 middleware/provider 契约、统一 HTTP 错误 envelope；QuickSql/UoW 原子持久化仍待接入。

## Phase 3 — 安全、身份、授权与多租户

- [x] 建立 `Atrium.Security` 的 `ICurrentUser` 契约、匿名默认值及只读取已认证 claims 的 ASP.NET Core scoped 实现。
- [x] 实现用户、角色、权限和 refresh token 数据模型及服务（QuickSql 表、PBKDF2-SHA256 内嵌迭代数的散列、锁定/禁用、`OwnerKey` 复合唯一索引）。
- [x] 实现 JWT Bearer 接入、自定义 token 签发与 refresh token 生命周期（kid 轮换、HS256 锁算法、单次轮换与 family 重放撤销、生成的 login/refresh/logout 端点与 OpenAPI security scheme）。
- [x] 实现权限策略、资源授权及后台作业显式执行主体上下文。
- [x] 实现租户解析、验证、上下文及共享库/独立库路由策略。
- [x] 覆盖跨租户读取、链式更新/删除、跟踪保存与每租户独立库路由的边界测试。
- [x] 覆盖批量写与原生 SQL 旁路的租户策略与测试（`UpdateRange` 跨租户被拒；`orm.Ado` 不继承过滤器已由测试固定，规则是手写语句必须自带租户谓词）。
- [x] 为 host 管理/迁移提供显式受控的跨租户执行 API（`IAtriumCrossTenantScope`：用途必填、审计日志、专用无过滤 scope、拒绝重入）。

## Phase 4 — QuickSql、UoW、事件、审计与设置

- [x] 实现 QuickSql ORM / 模块数据库上下文（`AtriumDbContext`）注册。
- [x] 仓储与各类扩展点改为约定扫描自动注册（见 §3.4）：`AddAtriumApplication` 在模块配置阶段之后扫描根模块程序集的引用闭包，按三条规则登记（集合契约 `[AtriumCollectionContract]`、`I`+实现名的单服务匹配、`AtriumDbContext` 派生自注册），先启动的显式注册优先、歧义在组合期抛、结果作为 `AtriumConventionReport` 供启动诊断。已摘掉 Identity/Authorization/Jwt/AuditLogging/Idempotency.QuickSql/AspNetCore 的 20 条手写注册；顺序敏感的贡献者用 `[AtriumRegisterServices(Order = n)]` 表达。AOT profile 的等价源生成清单为**预留项**，v1 不要求也不宣称支持（见 §12.2）。
- [x] 实现模块迁移贡献（schema contributor）与种子数据初始化（baseline / versioned）。
- [x] 提供可重跑的 DbMigrator 入口与迁移记录恢复策略：`AtriumDbMigrator.RunAsync` = 一次 schema sync + 每贡献者一个 scope/工作单元，版本行与种子同事务，中断后从失败的那个继续（4 个用例）。
- [x] SQL 文件级版本化 migration 与校验和落地：`IAtriumSqlMigrationContributor` + 嵌入资源约定（`AddAtriumSqlMigrations<TModule>()`），按目标库各跑一遍、脚本与运行行同事务、版本按段数值排序、改历史脚本直接拒（8 个用例，见 §5.4）。
- [x] 实现 UoW 的事务、提交、回滚及多上下文边界。
- [x] 将幂等记录持久化接入 QuickSql/UoW，验证业务写入与幂等完成记录同事务提交。
- [x] 实现领域事件调度及提交前/提交后处理语义（UoW pre/post-commit 挂点 + `Atrium.EventBus.Local`，participant 仅在确有提交前回调时二次保存）。
- [x] 实现 provider-neutral 缓存契约与 QuickRedis provider，权限失效改为模式删除，跨实例即时可见。
- [x] 审计按 §11.1.1 补全：四类记录（根/动作/变更/错误）、请求参数摘要、响应内容（默认关，永久排除 `/api/auth`）、错误明细三段（栈与 `Data` 默认不入库）、`[DisableAtriumAuditing]` 支持类型/方法/参数/属性、忽略清单与脱敏器可配置、`UseAtriumAuditLogging()` 中间件（在 `Atrium.AspNetCore`，理由见 §11.1.1）。测试册含 6 个活宿主用例。
- [x] `IAtriumCache` 扩面（键管理 / Hash / Set / ZSet，不做 list/stream/pub-sub），删除框架内进程内 provider 与 `AtriumCachingOptions`，provider 由运行项目接入，缺 provider 时解析在启动期抛错；测试册用 `AtriumTestCache`（约定注册）离线跑，新命令族另有 3 个活 Redis 用例。
- [x] 实现设置存储与覆盖规则（`Atrium.Settings` + `Atrium.Settings.QuickSql`）：声明式定义、`用户→租户→主机→部署配置→默认` 覆盖链、Scope 作为可改上限、类型与 AllowedValues/长度校验、敏感项默认不出列表、`OwnerKey` 唯一索引、可选缓存与前缀失效。12 个用例覆盖，见 §11.2。
- [x] 覆盖迁移重跑、种子幂等、事务失败恢复和事件顺序测试：迁移重跑与逐贡献者恢复见 `AtriumDbMigratorTests`；事务失败恢复新增 `AtriumEndpointUnitOfWorkTests`（生成的端点默认进工作单元、写失败回滚、拒绝保留证据、`CommitOnRejection` 在幂等持有的边界里同样生效），事件顺序见 `AtriumEventBusTests`。
- [x] HTTP 管线改为贡献者组合：`UseAtriumPipeline()` + `IAtriumPipelineContributor` + `AtriumPipelineOrder`，卫星包各自交付 middleware 位置，扫描缺席时记警告而非静默（见 §6.2.1）。
- [x] 数据保留落地：`IAtriumRetentionParticipant` 约定注册、`AtriumRetentionRunner` 分批跨库一轮、`Atrium:Retention` 节律；幂等只删已完成、审计只删本应用、refresh token 过宽限期（见 §11.7）。
- [x] QuickSql 可由配置注册（`Atrium:QuickSql` 的 DbKind/连接串/SchemaSync/CommandTimeoutSeconds），常规部署不再写数据访问代码（见 §5.4）。
- [x] 保留清理加跨实例互斥：`IAtriumRetentionGate` + `AtriumRetentionLease`，一轮一个实例，租约到期自然放行、被顶替的持有者释放不掉活租约（见 §11.7）。
- [x] 补齐 ABP 对齐的两处：`IRepository<TEntity>` 改为**不带键**的单泛型别名（不像 ABP 那样用 object 键，避免装箱后键相等与参数类型的问题），框架自身实体声明 `IEntity<TKey>` 因而也自动获得默认仓储；`IAtriumAuditLogContributor` 落地（ExtraProperties 列 + 优先级：应用命名 > 贡献者 > 路由 > unspecified，贡献者逐个包错不丢行），HTTP 侧的动作名改由中间件用 `SetActionIfUnset` 写、删掉需要 IHttpContextAccessor 的端点贡献者。`IRepository<TEntity,TKey>` 三契约由新的扫描后扩展点 `IAtriumConventionExtension` 按会话的 `DbSet` 自动发布（TryAdd，显式注册仍优先），一律走跟踪读写以保住租户过滤、软删改写、审计戳与乐观并发；偏离 ABP 四处并写明理由——排序是字符串（QuickSql 无 IQueryable）、无 `includeDetails`、无 object 键别名、不开放硬删（9 个用例，见 §5.4）。
- [x] 转发头与相关性补上框架贡献者（顺序 50/60）：默认不开、必须点名代理，相关性 id 采纳并回写响应头（见 §6.2.1）。
- [x] 管线步骤改为"可解析才算生效"：只引用不配库的宿主不再每请求 500，显式要求却建不起来时启动即报（见 §6.2.1）。
- [x] 保留清理每种数据单独可关（可空时长），并登记框架占位（`TryAddFrameworkDefault`/`ReplaceFrameworkDefault`）让模块只替换自己的默认（见 §3.4、§11.7）。
- [x] 审查组三（validation / object-mapping / data / generators / conventions）已跑完并落地两条高危：约定扫描不再因 `[AtriumRegisterServices]` 放开契约发现（`IDisposable`、经基类的 `IHostedService` 不再被发成服务）、mapper 注册类型与方法按程序集命名（跨模块 CS0121 不可能发生）；另加两条：基类接口不提升、类生命周期与集合契约冲突时组合期抛错。
- [x] 审查组三中等项落地：`AtriumValidationService<T>` 现按类型祖先链收集校验器（`IAtriumValidator<in T>` 的逆变过去不被容器兑现，基类校验器静默不跑）、基接口上声明的 `[AtriumRoute]` 端点不再被静默跳过（连继承的授权一起取）、`ATRIUMMAP001` 降为 warning 并给出登记办法、`IsVisibleToClients` 删除（无消费者的开关是假边界）。
- [x] 跨 Provider 活靶接入：`tests/Atrium.Core.Tests/LiveDbTargets.cs`，默认关（`ATRIUM_LIVE_DB=1` 才跑）。连接串按 环境变量 → 本仓 `atrium-test.<p>.connection.local.txt` → 兄弟仓 `../sql/quicksql-test.<p>.connection.local.txt` 取，不把凭据复制进第二个仓；只用自建的 `atrium_it` 库，建不了就跳过。首轮 2026-12-07 实跑 PG / MySQL / 虚谷（OceanBase 当时未启动）。
- [ ] **高危，影响已发布的 1.0.0（MySQL）**：`AtriumPermissionGrant` 的四列唯一索引名 `IX_AtriumPermissionGrant_OwnerKey_ProviderName_ResourceId_PermissionName` 长 71 字符，超 MySQL 标识符 64 上限，**结构同步建到该索引就被库拒绝** —— 等于 Atrium.Identity 在 MySQL 上建不出这张表。QuickSql 的 `[Index]` 不能自定义名，fluent 侧 `HasIndex(name, unique, members)` 可以 → 修法：把超长索引迁到 fluent 契约给短名（或上游对超长名截断+哈希）；其余 `[Index]` 组合按同一口径排查。
- [ ] **待复现，勿当既成事实引用（PostgreSQL）**：活靶上建表 DDL 用的是带引号保留大小写的标识符，而 `orm.Delete<T>()` 生成的 DML 表名没加引号，被 PG 折叠成小写后报 `relation "atriumidempotency" does not exist`。先确认是 QuickSql 引号策略不一致还是本仓声明路径差异，再决定写进哪边文档。
- [ ] MySQL 的 DDL 隐式提交到底留什么半份，还没有事实用例；等索引那条修完补一条实测记录（§5.4 目前只写明机制与后果）。
- [x] 活靶顺带修掉的两条：字符串主键只写 `[MaxLength]` 时 MySQL 收到 `Id TEXT NOT NULL` 主键并拒建（改为同时声明 `[QuickColumn(Length = 64)]`，影响 `AtriumSqlMigration` / `AtriumIdempotency` / `AtriumDataSeedVersion`）；迁移脚本改为**按语句分发**（虚谷上 `INSERT …; INSERT …` 只执行了第一条，见 `AtriumSqlScript` 与其用例）。
- [ ] 跨程序集重复 mapper 只能在组合期发现（Roslyn 每个编译只看得见自己的语法树，编译期无从比对）：这是工具链边界，不是漏实现；`ATRIUMMAP002` 覆盖同编译内的重复。
已实测驳回的审查说法（不是待办，留此免得有人照“修”）：继承属性的 `[Required]` 确实会被校验；`CancellationToken` 没有被误绑定；软删除同时改写入路径而不只是读；重复设置名确实启动即失败；端点确实把 `RequestAborted` 传给了服务方法；仓内不存在 `[AtriumDomainEventHandler(Order=n)]` 这颗特性。
- [x] 管线覆盖 §6.2 全部步骤，除请求上限——**决定不做中间件**：413 由传输层先于管线抛出，再包一层会与 Kestrel 配置互斥；端点级例外走 `[RequestSizeLimit]`/`[DisableRequestSizeLimit]`（见 §6.2.1）。
- [x] 审查组三剩余项：标量参数上的 DataAnnotations 现在真的生效（生成器重建属性实例 + `AtriumValueValidator`）、逆变校验器按类型祖先链收集、基接口路由可生成且不再误报、`ATRIUMMAP001` 降为 warning、`IsVisibleToClients` 删除。

## Phase 5 — 队列、后台作业、通知与存储

- [ ] 实现有界本地队列、RabbitMQ provider 及 Outbox/Inbox。
- [ ] 接入 QuickJob Host、执行 scope 和 QuickSql 持久化适配。
- [ ] 实现 SignalR 认证、授权及租户/用户 group 隔离。
- [ ] 实现短信抽象和阿里云 provider，覆盖回执、幂等和有界重试。
- [ ] 实现对象存储抽象、MinIO、阿里云 OSS 和本地开发 provider。
- [ ] 验证私有桶授权、临时访问、流式大文件和 provider 故障恢复。

## Phase 6 — 性能、兼容性与发布

- [ ] 为 API、QuickSql UoW、事件/队列和对象存储建立可重复基准与性能预算。
- [ ] 验证 .NET 11 JIT 基线行为。trimming/AOT 兼容性属**预留 profile**，启用时再连同清单生成器、聚合入口与 publish 冒烟一起落地（§12.2）。
- [x] 可运行的 quick-start 示例：`src/Atrium.Sample`（无需数据库/Redis/JWT 密钥，`dotnet run` 即起，含端点试用与说明）。
- [ ] 模块开发指南（新增一个业务模块该写哪些文件、如何声明模块与种子/迁移）。
- [ ] 完善配置参考（`Atrium:*` 全节对照表）、升级/迁移说明和可观测性文档。
