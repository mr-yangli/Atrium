| `AlwaysRecordOnFailure` = `true` | 异常或被拒时仍记录，即绕过"安全方法不记"这条过滤；`IgnoredUrlPrefixes` 与端点上的 `[DisableMotteAuditing]` 仍然优先（它们表达"这个端点不许记"） |# Motte 模块化单体框架架构设计

> 状态：架构持续演进；当前已实现 `Motte.Core` 模块骨架、Options 启动校验、基础错误/结果契约、`Motte.AspNetCore` 统一 HTTP envelope/全局异常处理、编译期动态 API endpoint 生成及其验证管线、可选 endpoint JSON 载荷加解密、模块化 OpenAPI/Scalar 集成、当前用户抽象与 correlation id、多租户解析与隔离、缓存抽象（provider 由宿主接入，框架不内置实现）、权限策略/资源授权与显式执行主体、`Motte.Identity` 的用户/角色/权限授予/refresh token 数据与服务（PBKDF2-SHA256 可升级散列、锁定与禁用、单次轮换与重放撤销）、`Motte.Authentication.Jwt` 的签发/Bearer 校验/登录刷新登出端点、QuickSql 上的显式工作单元/事务边界、与 UoW 同事务提交的 QuickSql 幂等存储、受控跨租户数据 scope、QuickRedis 共享缓存 provider（跨实例权限失效）、四类记录的审计系统与 `UseMotteAuditLogging()` 中间件、§3.4 的约定注册扫描、以及带覆盖链与敏感掩码的 `Motte.Settings`。其余能力仍待实现。
> 项目名称：Motte；框架模块、程序集和 NuGet 包统一使用 `Motte.*` 前缀。
> 目标运行时：.NET 11，框架运行时项目以 `net11.0` 为基线。

## 1. 目标与边界

建设一个开箱可组合的 ASP.NET Core 模块化单体框架，借鉴 ABP 的模块依赖、生命周期和横切能力组织方式，并以仓库中已有的 QuickSql、QuickJob、QuickRedis、QuickId 为基础集成。所有模块在同一进程、同一部署单元中运行；模块边界用于隔离职责和依赖，不代表微服务边界。

希望应用开发者能够组合模块，声明应用服务和实体，并获得统一的 HTTP API、认证授权、租户上下文、工作单元、事件、审计、配置、后台任务和对象存储能力，而不是先搭一套基础设施。

### 本提案明确不做

- 不把现有独立库合并为单一仓库，也不改动它们的现有源码。
- 不复刻 ABP 的全部功能，也不依赖 ABP Framework。
- 不采用 ASP.NET Core Identity；用户、角色、权限和令牌生命周期由框架模块管理。
- 不使用 Swagger UI；API 文档 UI 使用 Scalar。
- 不承诺跨 SQL 数据库与 RabbitMQ 的 exactly-once 或分布式事务。
- 不把 QuickJob 调度器当作消息代理，也不把 RabbitMQ 队列当作定时任务存储。
- 不在没有基准数据时宣称比其他框架更快。

## 2. 已确认的架构决策

| 主题 | 决策 |
|---|---|
| 交付 | 先形成架构文档；实现另行启动 |
| 形态 | ABP-inspired 模块化单体，同一 ASP.NET Core Host 部署 |
| 运行时 | 直接面向 .NET 11；使用当前 SDK 支持的最新 C# / BCL 特性，默认启用 `runtime-async=on`；其他预览/运行时特性需先验证兼容性与收益 |
| ORM | QuickSql；实体 ID 使用 QuickId |
| 后台作业 | QuickJob 用于 cron、interval、scheduled、on-demand 作业 |
| 缓存/协调 | `Motte.Caching` 只出契约、不注册任何实现；provider 由运行项目决定（默认集成 `Motte.Caching.QuickRedis`）。缺 provider 且图中有消费者时启动期抛错，绝不静默退化为节点本地缓存。缓存不作为持久化队列或 SQL 事务替代品 |
| 依赖注入注册 | 符合命名/接口约定的实现（仓储、领域事件 handler、各类 contributor、模块类）在**启动期按约定扫描自动注册**，扫描根由宿主给出；AOT/裁剪是**预留 profile**，当前不要求也不宣称支持（§12.2） |
| 认证 | 自定义用户/角色/权限模型 + JWT Bearer；不依赖 Identity |
| 租户 | 混合策略：共享数据库与每租户独立数据库按租户配置 |
| 消息队列 | 本地有界内存队列 + RabbitMQ 持久化生产实现 |
| 对象映射 | 显式映射契约，优先源代码生成；复杂映射允许手写 |
| 外部参考 | 每个模块实现前对照 ABP 对应模块（§5.7）；借设计不借命名，不引 ABP Framework 依赖 |

| 数据验证 | API 输入验证 + 应用用例验证 + 领域不变量分层执行 |
| 对象存储 | MinIO provider + 阿里云 OSS 原生 provider + 本地开发实现；各 provider 独立验证 |
| 短信 | `Motte.Sms` 契约与 `Motte.Sms.Aliyun` provider 分离 |
| API 文档 | ASP.NET Core OpenAPI 描述 + Scalar UI，不引入 Swagger UI |
| 性能 | 源代码生成优先、异步与有界并发、低分配；性能数字需经基准验证 |

### 2.1 能力现状与新增工作

仓库已有的库不等于框架模块已经完成：

| 能力 | 可复用基础 | 框架仍需提供 |
|---|---|---|
| 数据访问 | QuickSql 多方言、工作单元/变更跟踪、事务、全局过滤器、AOP、实体源生成器 | 框架级 UoW 协调、租户接线与写路径安全约束 |
| ID | QuickId | 框架默认 ID 生成策略和实体约定 |
| 定时/后台作业 | QuickJob 调度器、重试、并发门、`IJobStore` 接缝 | Host 生命周期适配、作用域执行器、可选 QuickSql 持久化 JobStore |
| Redis | QuickRedis 客户端 | 缓存适配、分布式协调适配；按需引用 |
| HTTP API | ASP.NET Core | 应用服务 API 源生成器、统一响应/异常管线、权限元数据 |
| 对象映射 | `Motte.ObjectMapping` 强类型 mapper 契约和 `Motte.ObjectMapping.Mapperly` 源生成集成 | 业务映射规则、复杂转换/投影指南及映射专项测试 |
| 用户与令牌 | ASP.NET Core JWT Bearer 等底层组件 | 不依赖 Identity 的用户/角色/权限模型、令牌签发和 refresh token 生命周期 |
| 消息队列 | 尚无仓库内 RabbitMQ 框架模块 | 本地传输、RabbitMQ 适配、重试/DLQ、Outbox/Inbox |
| 对象存储 | 尚无仓库内存储模块 | MinIO、阿里云 OSS、本地 provider 与私有访问策略 |
| 短信 | 尚无仓库内短信模块 | provider 抽象、模板/签名配置、发送状态与回执处理 |
| API 文档 UI | `Microsoft.AspNetCore.OpenApi` + Scalar provider | 业务 API tags/summary、认证 scheme transformers 按模块贡献 |

RabbitMQ、身份模块、对象存储 provider、框架本身都应作为**新建的集成模块**设计；不得在文档中表述为现有 QuickNet 库已具备。

## 3. 总体分层与依赖规则

```text
                         ┌────────────────────────────┐
                         │        App Host            │
                         │ composition / config / run │
                         └──────────────┬─────────────┘
                                        │
                         ┌──────────────▼─────────────┐
                         │ ASP.NET Core / Scalar / API │
                         └──────────────┬─────────────┘
                                        │
               ┌────────────────────────▼──────────────────────┐
               │ Application services / validation / policies  │
               └────────────────────────┬──────────────────────┘
                                        │ ports/contracts
               ┌────────────────────────▼──────────────────────┐
               │ Domain modules / shared kernel / domain events │
               └────────────────────────────────────────────────┘

     Infrastructure adapters implement application/domain ports:
     QuickSql | RabbitMQ / local queue | QuickJob | QuickRedis | S3 / local
```

### 3.1 依赖纪律

1. 领域层不引用 ASP.NET Core、QuickSql、RabbitMQ、S3 SDK 或 Redis 客户端。
2. 应用层依赖领域模型和明确的应用契约；基础设施实现这些契约。
3. HTTP/API 层只负责协议、绑定、认证/授权入口和响应映射，不承载业务规则。
4. 模块之间通过公开的 Contracts/Application 接口或事件协作，不读取对方的 ORM 实体、仓储实现或内部表。
5. 共享内核只放稳定、跨模块必要的原语（ID、租户/用户标识、时钟、结果/异常类型等），不能成为所有模块的公共杂物箱。
6. 模块依赖图必须无环；启动时输出/校验模块依赖和缺失 provider，并在启动阶段失败，不延迟到首次业务请求才暴露配置错误。
7. 单体内部可用进程内调用；需要可靠异步/跨进程扩展的契约应以消息形式显式建模，不把任意模块调用暗中变成 RPC。

### 3.2 模块生命周期

每个模块声明唯一标识、版本、依赖、配置选项和注册入口。Host 收集模块后按依赖图拓扑排序，并用稳定顺序处理同层模块。模块清单与符合约定的服务实现由框架在启动期按约定注册（见 §3.4），不在宿主里手写一串 `AddScoped`。反射式约定扫描是**目前唯一的注册路径**；AOT 档位将来若启用，同一批描述符改由源生成器产出（预留，见 §12.2）。

生命周期参考 ABP 的模块配置/应用初始化阶段，并针对本框架收敛为：

1. `PreConfigureServices`：依赖模块可覆写默认选项/约定，禁止在此阶段解析尚未构建的容器。
2. `ConfigureServices`：注册模块服务、选项、生成器产物和 provider。
3. `PostConfigureServices`：完成依赖其他模块注册结果的装配；校验配置和必需 provider。
4. 容器构建后按依赖序执行 `OnPreApplicationInitialization`、`OnApplicationInitialization`、`OnPostApplicationInitialization`；框架异步启动路径提供对应的 `Async` 入口。
5. 关闭时按依赖逆序调用 `OnApplicationShutdown`（及其异步入口），停止接收新工作并在有界时间内 drain/取消后台消费者。

启动器在首次业务流量前校验缺失依赖、重复模块 ID、依赖环与配置错误。运行期服务不得自行创建第二个根 DI 容器；后台消费者每条消息建立独立 DI scope。

模块可以提供默认注册，但不能静默替换宿主显式选择的 provider。生产启动应校验 JWT 密钥、RabbitMQ 持久化配置、租户路由、对象存储私有设置等必需项。

### 3.3 工程与代码质量约束

1. **现代语法与高性能**：以 .NET 11 为目标，使用当前 SDK 支持的最新 C# 语法和 BCL 能力；框架默认启用 `runtime-async=on`。设计时优先异步 I/O、取消令牌、源代码生成、低分配和有界并发，避免阻塞式异步、热路径反射及无界队列。`ValueTask` 等增加 API 复杂度的优化只在适用且经验证时采用。
2. **按功能审查后提交**：每项功能完成后先检查实现、边界条件、异常与取消语义、线程/资源生命周期和相关测试；运行适用的格式、构建与测试检查。发现问题必须修正并复查，确认无遗留问题后再为该功能创建提交；不把未经审查或验证失败的实现作为完成提交。
3. **完善且有目的的注释**：公开 API、模块扩展点和不直观的约束应提供清晰的 XML 文档或代码注释；复杂流程说明原因、顺序、不变量及安全/性能取舍。注释与实现保持同步，不重复描述一眼可见的代码行为。
4. **先对照 ABP 再实现**：每个模块动手前先看 ABP 对应模块的文档与开源源码（对照表见 §5.7），借语义、边界与取舍，不抄 API 名、不引 ABP 包依赖。与 ABP 有意不同的地方必须在文档里写清原因（如 §11.1.1 审计）。


### 3.4 约定注册与扫描

凡是能由命名或接口约定推断出关系的类型，一律框架自动注册，宿主和模块作者不手写 `AddScoped` /
`TryAddEnumerable`：漏一行就是"看起来配好了、运行时没有服务"。约定覆盖：

- 模块类（`MotteModule` 派生）与 `[DependsOn]` 图。
- 仓储：接口 `IOrderRepository` → 实现 `OrderRepository`（按接口名去 `I` 前缀匹配）；聚合根通用仓储一次性注册开放泛型。
- 领域事件 handler（`IMotteDomainEventHandler<TEvent>`）、权限定义 provider、授权值 provider、资源规则 evaluator、
  租户解析 contributor、种子 contributor、schema contributor、审计 contributor 等 `IEnumerable<TContract>` 消费的实现集合。
- 模块自己的 typed `DbContext`（默认 Scoped）。

规则与边界：

1. **扫描根由宿主决定**：从根模块所在程序集出发，沿其引用闭包传递展开；不扫 `AppDomain` 全量（会命中无关 DLL、启动更慢、
   且 AOT 下拿不全）。插件场景由宿主显式追加程序集，或整体覆盖扫描集。
2. 只在**组合期跑一次**，运行期零反射；结果写启动诊断（谁被注册成什么生命周期），便于发现意外命中。
3. 幂等 + 查重：同一实现重复命中不叠加注册；同一契约出现两个候选实现（歧义）时启动期抛，而不是靠注册顺序赌一把。
4. 生命周期由约定默认（仓储/上下文 Scoped，无状态 provider Singleton），需要例外用显式特性标注（如
   `[MotteExposeServices]` / `[MotteUnitOfWorkLifetime]`）而不是退回手写。
5. 显式注册永远优先：宿主自己 `AddScoped` 过的服务，扫描不再覆盖——自动注册是默认值，不是强制。
6. **AOT/裁剪是预留项，不在当前路线**（2026-12-06 决定）：今天只有规则 1–5 的反射扫描这一条路径，任何文档、包元数据与测试都不得宣称 AOT/裁剪支持。将来启用时必须**成套**落地，缺任何一件都不算接通：`Motte.Generators` 产出的显式描述符清单、跨程序集的清单聚合入口、QuickSql 侧唯一的聚合 `GeneratedEntityLookup`（§5.4）、linker analyzer + `dotnet publish` + 真实执行冒烟测试，且清单注册与扫描注册必须给出同一份描述符集合（用同一批用例对拍），否则 AOT 冒烟直接红（见 §12.2）。

落地形状（2026-12-04）：`Motte.Conventions.MotteConventionScanner.Register(services, rootAssembly, discovery)`
由 `AddMotteApplication<TModule>(configureDiscovery)` 在三个阶段配置**之后**调用，因此模块与宿主的手写注册天然优先。
只有三条规则，结果可解释：契约上的 `[MotteCollectionContract(lifetime)]` 收集实现为集合服务；`I`+实现名精确匹配的
接口注册为单服务（默认 Scoped）；派生自 `MotteDbContext` 的类型注册自己（上下文按具体类型解析）。例外写在类上：
`[MotteRegisterServices(lifetime, Services = ..., Order = n, Ignore = true)]`——生命周期与顺序就近声明，不再退回一串手写行。
审查后收紧的三条扫描边界（各有用例）：`[MotteRegisterServices]` 只改生命周期/顺序/显式清单，**不放开契约发现**——过去带这个特性的类会把自身实现的每个公开接口都发成服务，`IDisposable` 进容器、继承自基类的 `IHostedService` 也被登记，作业可能被宿主自己启动；只看类型**自己声明**的接口，基类带来的不算；类上声明的生命周期与 `[MotteCollectionContract]` 不一致时**组合期抛错**，而不是让契约静默覆盖（Scoped 实现塞进 Singleton 集合，要么 `ValidateScopes` 下炸，要么在生产里扣住作用域依赖）。
扫描集 = 根模块程序集的引用闭包，跳过 `System*`/`Microsoft*`/`Quick*` 等程序集，并要求候选程序集直接引用某个
`Motte.*`（不引用就不可能实现我们的契约，省掉整轮元数据读取）；宿主可追加或整体替换扫描集。歧义（同一单服务契约两个候选）
在组合期抛 `MotteModuleException`；登记结果存成 `MotteConventionReport` 单例供启动诊断，重复扫描不叠加。
**有意保留手写**的两类：需要"同一实例服务多个契约"的门面（如 `MotteAuditLogWriter` 同时充当
`IMotteAuditLogWriter`/`IMotteEntityChangeSink`，约定会给每个描述符各建一个实例），以及名字不匹配的默认实现
（`EmptyPermissionGrantStore` → `IPermissionGrantStore`）。

**扫描后的扩展点 `IMotteConventionExtension`**：有些注册只能从扫描结果推导——持久化包要等知道「哪些会话声明了哪些实体」才能发默认仓储。中立层因此不猜类型名：扫描在登记完成后调用已发现的扩展，扩展直接往同一个 `IServiceCollection` 里加描述符，并把新增条目写进同一份 `MotteConventionReport`（报告要的是组合期最终结果，不只是三条规则的命中）。扩展由扫描直接实例化（需要无参构造），因为此时容器还没建起来。

## 4. 建议的解决方案与模块边界

只把有独立职责、依赖边界或可替换 provider 的能力拆成模块；不要为了对齐 ABP 的包数量而拆包。基础模块由 Host 组合，provider 和按需 HTTP 能力仅在应用启用时引用。可以提供一个默认组合包简化“拿来就用”，但不把所有第三方 SDK 强行传递给应用。

```text
framework/
  src/
    Motte.Core
    Motte.Generators                 # 单个 analyzer 包；按需生成模块清单、代理、映射和 endpoint
    Motte.DynamicProxy
    Motte.Ddd.Domain.Shared
    Motte.Ddd.Domain
    Motte.Ddd.Application.Contracts
    Motte.Ddd.Application
    Motte.ObjectMapping
    Motte.Validation
    Motte.Security
    Motte.Identity
    Motte.Authentication.Jwt
    Motte.Authorization.Abstractions
    Motte.Authorization
    Motte.MultiTenancy.Abstractions
    Motte.MultiTenancy
    Motte.Data
    Motte.Uow
    Motte.QuickSql
    Motte.Caching
    Motte.Localization
    Motte.EventBus.Abstractions
    Motte.EventBus.Local
    Motte.EventBus.QuickSql
    Motte.BackgroundJobs.QuickJob
    Motte.BackgroundJobs.QuickSql
    Motte.AuditLogging
    Motte.Settings
    Motte.BlobStoring
    Motte.BlobStoring.QuickSql
    Motte.Sms
    Motte.AspNetCore
    Motte.AspNetCore.HttpApi.Abstractions
    Motte.AspNetCore.HttpApi
    Motte.AspNetCore.Scalar
    # 按需 provider / host 能力
    Motte.Caching.QuickRedis
    Motte.AspNetCore.Serilog
    Motte.AspNetCore.Crypto
    Motte.AspNetCore.SignalR
    Motte.EventBus.RabbitMq
    Motte.BlobStoring.Minio
    Motte.BlobStoring.Aliyun
    Motte.BlobStoring.FileSystem     # 仅开发/测试
    Motte.Sms.Aliyun
    Motte.Sample                # 离线 quick-start，不是要发布的框架包
  tests/
```

上表的基础模块对应已确定的框架功能；RabbitMQ、Redis、Serilog、载荷加密、SignalR、短信和对象存储 provider 按部署/应用实际启用。若当前应用不发送短信、不使用 Redis 或不需要实时推送，就不引用对应 provider/能力包。MinIO 使用自己的 provider，不额外引入未选择的 AWS/S3 产品模块；阿里云 OSS 使用原生 provider。所有 source generator 放在一个 analyzer 包中，消费者只通过 `Analyzer` 引用，不把 Roslyn 运行时依赖传递到应用。

### 4.1 命名约定

**名字的两次变更，都因为发布面而不是审美**：

- 2026-11 原名 **Spark**：实测 `Spark.Core`、`Spark.AspNetCore` 已被 nuget.org 上他人占用；候选品牌写法 `Spark:` 也不成立——包 ID 只允许字母、数字、`.`、`-`（`dotnet pack` 对含 `:` 的 ID 直接报"包含无效字符"），而 `:` 同时在 Windows 文件名与 C# 标识符里非法。
- 2026-12-03 改为 **Atrium**：取"一个屋顶下、各房间围绕共享中庭开门"，正是模块化单体的形状；当时查得整条 `Atrium.*` 在画廊上无同名包。
- 2026-12-07 改为 **Motte**：真要发布时 27 颗包全部得到 409 `The package ID is reserved`——页面 404、搜索无同名包、也不是别人占用，是平台预留。**教训写死在这里：在 nuget.org 上"查不到同名包"不等于"这个 ID 允许你用"，预留状态无法预先查询，只有推一颗才知道。** 新词取 motte-and-bailey 的 motte（人工土丘上的主堡，四周外郭院落拱卫），语义仍是"内核 + 拱卫它的模块"；一个词同时用作仓库名、命名空间、类型前缀与包 ID（装 `Motte.Identity`，写 `using Motte.Identity;`）。
- 被占用的备选裸词实测清单：`Keystone`/`Anvil`/`Bedrock`/`Meridian`/`Wildfire`/`Beacon`/`Blaze`，以及结构语义一路的 `Axle.*`（`Axle.Core` 页面 200）、`Keel.*`（`Keel.Infra.*`）、`Truss.*`（`Truss.Domain/.Messaging/.AspNetCore`——连分包命名形状都撞）、`Lintel.*`、`Bailey.*`；相对干净的是 `Cloister.*`/`Donjon.*`/`Barbican.*`/`Pier.*`/`Mast.*`。`Motte.*` 没有踩到预留：2026-12-08 二十七颗 1.0.0 全部推送成功并按 §4.2 的口径核对上架。

历史上叫过 Spark、Atrium 的痕迹应已全部清除，发现残留（含 URL、包名、表名、诊断号）请一并改掉。

命名按 ABP 常用的“框架前缀 + 模块名 + provider/layer 后缀”收敛，先保证项目名、命名空间和模块类名一一对应：

- 框架项目/包使用 `Motte.<Module>`；可替换实现使用 `Motte.<Capability>.<Provider>`，如 provider-neutral `Motte.Data` 与 `Motte.Uow` 配合 `Motte.QuickSql`，以及 `Motte.Caching` + `Motte.Caching.QuickRedis`、`Motte.Localization`、`Motte.EventBus.RabbitMq`、`Motte.BlobStoring.Minio`。
- 日志直接使用 `Microsoft.Extensions.Logging`，不额外定义 `Motte.Logging` 包；`Motte.AspNetCore.Serilog` 是可选的 ASP.NET Core/Serilog 集成，不把 Serilog 引入 Core。
- 模块发现、依赖排序和启动生命周期属于框架基础能力，直接放在 `Motte.Core`（可使用 `Modularity` 命名空间/目录），不单独拆 `Motte.Modularity` 项目或包。
- `Motte.DynamicProxy` 与 `Motte.AspNetCore.HttpApi` 是不同能力：前者为 DI 服务提供拦截器/代理管线，后者将应用服务契约生成 HTTP endpoint。源生成是默认实现；不为未要求的 Castle runtime proxy 增加依赖。
- 业务项目以组织/产品/业务模块为根（例：`Acme.Shop.Orders`），按 `.Domain.Shared`、`.Domain`、`.Application.Contracts`、`.Application`、`.QuickSql`、`.HttpApi`、`.HttpApi.Client`、`.DbMigrator` 和应用级 `.HttpApi.Host` 分层。
- 动态 API 是 HTTP API 层的一项约定/生成能力，不单独命名为 `DynamicApi` 模块。ABP 的自动 API Controller 属于 `Volo.Abp.AspNetCore.Mvc` 集成；本框架采用 Minimal API endpoint 生成，因此模块命名为 `Motte.AspNetCore.HttpApi`，业务端仍使用 `.HttpApi` 项目后缀。
- 模块入口类型以完整模块名加 `Module` 结尾，如 `OrdersDomainSharedModule`、`OrdersApplicationContractsModule`、`OrdersQuickSqlModule`、`OrdersHttpApiModule`、`OrdersHttpApiHostModule`。
- 保留独立的 `Motte.Security` 公共安全模块；它定义 `ICurrentUser` 等跨身份、认证和授权使用的安全抽象，不替代这些具体模块。
- `Motte.Identity` 是框架自有的用户/角色/凭证模块，不是 ASP.NET Core Identity，也不依赖 `Microsoft.AspNetCore.Identity`。
- 多租户分为无 Web/ORM 依赖的 `MultiTenancy.Abstractions` 与实现模块；HTTP 请求解析放在通用 `Motte.AspNetCore`，QuickSql 的租户过滤和连接路由由 `Motte.QuickSql` 接入，不另拆仅供单一 Host 使用的 provider 包。
- `Motte.Generators` 是构建期 analyzer，不是运行时模块；各项目只启用自己用到的生成器功能。
- provider 包仅在启用对应 provider 时引用；不要以 `Infrastructure` 或 `Common` 作为所有实现项目的兜底命名。

这些是逻辑模块边界，不要求 v1 就发布二十多个 NuGet 包。可以先少量程序集承载多个模块，待依赖稳定后再按同一命名约定拆包。

| 模块/项目名 | 负责内容 | 直接框架依赖 |
|---|---|---|
| `Motte.Core` | 模块发现/生命周期、DI 注册、时钟、ID、基础异常 | .NET 11 / Microsoft DI |
| `Motte.Generators` | 按 consumer 启用模块清单、代理、映射、校验和 endpoint 生成；仅编译期运行 | Roslyn analyzer APIs |
| `Motte.DynamicProxy` | 拦截器契约和 DI 服务代理；UoW、验证、审计等拦截器显式注册 | Core |
| `Motte.Ddd.Domain.Shared` | 稳定常量、枚举、权限/设置定义、共享值类型 | Core |
| `Motte.Ddd.Domain` | 聚合、领域规则、仓储契约、本地领域事件 | Domain.Shared、EventBus.Abstractions |
| `Motte.Ddd.Application.Contracts` | 应用服务契约、DTO、权限与 HTTP endpoint metadata | Domain.Shared、Authorization.Abstractions、HttpApi.Abstractions |
| `Motte.Ddd.Application` | 用例编排、应用服务、验证/映射/授权调用 | Domain、Application.Contracts、Validation、ObjectMapping、Uow |
| `Motte.ObjectMapping` / `Motte.Validation` | 显式强类型映射；输入/用例验证及结构化错误 | Core；Generators 可选生成实现 |
| `Motte.Data` | 数据过滤、软删除和种子数据契约；模块数据初始化契约 | Core、Domain.Shared |
| `Motte.Uow` | HTTP/job/consumer 共用的工作单元生命周期契约 | Core |
| `Motte.QuickSql` | 根级 QuickSql DI 注册、仓储适配、过滤/种子接线、租户路由、session/事务实现；每个 ORM 路由组只注册一次 | Data、Uow、QuickSql、QuickId；`QuickSql.Generators` 作为 Analyzer |
| `Motte.Security` | 当前用户与主体/声明约定；不存用户资料 | Core |
| `Motte.Identity` | 自有用户、角色、凭证、成员关系与 refresh token 数据 | Security、MultiTenancy.Abstractions、QuickSql |
| `Motte.Authentication.Jwt` | JWT Bearer 验证、token/refresh 生命周期、登录/刷新/登出端点 | Security、Identity、ASP.NET Core JWT Bearer；端点与文档方案另需 AspNetCore、AspNetCore.Scalar |
| `Motte.Authorization.Abstractions` | 权限、policy/requirements、资源授权契约与 `AuthorizeAttribute` | Core、Security、MultiTenancy.Abstractions、Microsoft Authorization |
| `Motte.Authorization` | permission policy provider/handlers、角色/用户检查、执行主体作用域 | Authorization.Abstractions、Security、MultiTenancy.Abstractions、Caching；授权数据经 `IPermissionGrantStore` 契约提供，不直接引用 Identity |
| `Motte.MultiTenancy.Abstractions` / `Motte.MultiTenancy` | 当前租户契约；租户解析、租户配置与成员校验 | Core；实现依赖 Security |
| `Motte.Caching` / `Motte.Caching.QuickRedis` | 缓存契约（string / hash / set / zset / 键管理）与并发合并；框架不注册实现，provider 由运行项目接入 | Core；Redis provider 依赖 Quick.Redis |
| `Motte.Localization` | 资源、文化查找与回退 | Core |
| `Motte.AspNetCore` | 请求文化/租户接线、异常与统一响应、限流、健康探针、请求限制 | Core、Security、MultiTenancy、Localization、ASP.NET Core |
| `Motte.AspNetCore.HttpApi.Abstractions` / `Motte.AspNetCore.HttpApi` | route metadata；应用服务到 Minimal API endpoint、参数绑定和 OpenAPI metadata | Core；实现依赖 Abstractions、Validation、Uow、ASP.NET Core |
| `Motte.AspNetCore.Scalar` | OpenAPI 聚合和 Scalar UI | HttpApi、ASP.NET Core OpenAPI、Scalar |
| `Motte.EventBus.Abstractions` / `.Local` | 领域/集成事件契约、本地有界分发 | Core；Local 使用 `System.Threading.Channels` |
| `Motte.EventBus.QuickSql` | Outbox/Inbox 持久化、QuickSql 同库事务和 dispatcher 状态 | EventBus.Abstractions、QuickSql、Uow |
| `Motte.EventBus.RabbitMq` | RabbitMQ transport、publisher confirm、retry/DLQ | EventBus.Abstractions、RabbitMQ client |
| `Motte.BackgroundJobs.QuickJob` | QuickJob 生命周期托管、DI scope 与 UoW executor | Core、Uow、QuickJob |
| `Motte.BackgroundJobs.QuickSql` | 生产环境持久 JobStore / claim lease | BackgroundJobs.QuickJob、QuickSql |
| `Motte.AuditLogging` / `Motte.Settings` | 操作/实体审计；系统/租户/用户运行期设置 | Core、Security、MultiTenancy、QuickSql；设置缓存依赖 Caching |
| `Motte.BlobStoring` / `.QuickSql` | 私有对象存取/授权契约；对象元数据与租户归属持久化 | Core、Security、MultiTenancy.Abstractions；QuickSql adapter 依赖 QuickSql |
| `Motte.BlobStoring.Minio` / `.Aliyun` | MinIO 与阿里云 OSS provider（分别按需引用） | BlobStoring、对应 SDK |
| `Motte.Sms` / `Motte.Sms.Aliyun` | provider-neutral 短信契约；阿里云发送/回执适配 | Core；Aliyun provider 依赖短信 SDK |
| `Motte.AspNetCore.Serilog` | 可选 Serilog request logging 接入，sink 由 Host 配置 | AspNetCore、Serilog.AspNetCore |
| `Motte.AspNetCore.Crypto` / `.SignalR` | 可选 endpoint 载荷加解密；可选实时 Hub | AspNetCore、Security；SignalR 另依赖 MultiTenancy |
| `Motte.BlobStoring.FileSystem` | 本地开发/测试对象存储 | BlobStoring |

业务模块只引用自己使用的契约和框架抽象；应用 Host 是 provider 组合根。身份、授权、租户、持久化、Outbox、后台作业之间的主要依赖方向如下：

```text
Application.Contracts -> Domain.Shared + Authorization.Abstractions + HttpApi.Abstractions
Application           -> Application.Contracts + Domain + Validation + ObjectMapping + Uow
QuickSql adapter      -> Domain contracts + Data + Uow
Identity              -> Security + MultiTenancy.Abstractions + QuickSql
Authorization         -> Authorization.Abstractions + Security + MultiTenancy.Abstractions + Caching
Identity                -> Authorization.Abstractions (implements IPermissionGrantStore) + Security + MultiTenancy.Abstractions + QuickSql
HttpApi Host          -> HttpApi + Authentication.Jwt + Authorization + MultiTenancy + QuickSql
EventBus.QuickSql     -> EventBus.Abstractions + QuickSql + Uow
EventBus.RabbitMq     -> EventBus.Abstractions
BackgroundJobs.QuickSql -> BackgroundJobs.QuickJob + QuickSql
```

不要建立没有实际用例的通用层：本方案不单独提供租户 Features、通用分布式锁、Castle runtime proxy 或 AWS/S3 provider。多实例后台任务通过 QuickJob 的持久 Store/claim lease 与幂等约束处理；若将来出现无法由这些能力满足的跨模块锁需求，再单独评估锁抽象。

动态代理默认由编译期生成接口代理；拦截器由 DI 显式注册和排序。生成器对不支持的签名给出编译诊断，不静默回退到运行时反射代理；代理只覆盖框架 DI 注册的服务，不代理手动 `new` 的对象或领域实体。动态代理不负责生成 HTTP endpoint。依赖注入只采用构造函数注入，v1 不增加属性注入。

### 4.2 发布口径

首发 **1.0.0 / 2026-12-08 / 27 颗**（`src/*/*.csproj` 里可打包的颗数，含 `Motte.Generators`；`Motte.Sample` 与测试册不打包）。以下五条是这次发布实际踩出来的，不是设想：

- **版本只写在 `Directory.Build.props` 的 `<Version>`**，各 csproj 只写 `PackageId` 与 `Description`；本仓**不打 git tag**（与 QuickSql 仓不同）。发布说明走 `<PackageReleaseNotes>`，它引用 `$(Version)` 所以抄不动，真正会漏的是"发新版却忘了加 CHANGELOG 小节"——`MotteReleaseConsistencyTests` 钉住 props 版本 == `CHANGELOG.md` 顶部小节 == 说明引用版本属性，并且禁止任何 csproj 自带 `<Version>`。
- **先提交、再打包**：nuspec 的 `<repository commit>` 取工作树状态，先 pack 后 commit 会让包自述一个不含该改动的 commit。打包门禁是 `dotnet build Motte.slnx -c Release --no-incremental` 零警零错 + 离线测试全绿。
- **只认两个证据**：推送侧看 `PUT … Created`（收下）或 `Conflict`（该 ID+版本服务端已持有，即重推一颗就能反证上一轮成功）；读侧看 `https://globalcdn.nuget.org/packages/<id小写>.<版本>.nupkg` 返回 200 **且**包内 `lib/**/*.dll` 的 SHA256 与本地产物一致。外层字节数会多约 13 KB（入库时加的仓库 countersignature），不许按大小一致判失败。
- **`--skip-duplicate` 会造假成功**：它把 409 打印成"包已存在"并以退出码 0 收工，所以批量脚本里不能同时用"跳过重复"和"按退出码计数"。
- **API Key 的两条硬约束**：① 新 key 的 Glob pattern 必须覆盖包 ID 前缀（这里是 `Motte*`）且 scope 选"Push new packages and package versions"，否则全新 ID 一律 403，而错误文本笼统得像 key 失效；② 读剪贴板、清洗空白、推送必须留在**同一段 PowerShell**里——本次先把 key 经 bash 变量转一手，`X-NuGet-ApiKey` 里带进一个 `\r`，二十七颗全在客户端就报 `New-line or NUL characters are not allowed in header values`，**零次上传**，看起来却像整批被拒。key 值不回显、不落盘，页面上那个 `Copy` 按钮在刷新前可重复取用。

读侧滞后实测：推送完成后第一轮 globalcdn 只有 1/27 返回 200，约七分钟后 27/27；而更早推的那颗曾 40 分钟仍 404。所以 404 在窗口内不构成失败判据，只有 `Conflict` + 内层哈希能定案。

**本机做不出"真还原"的证据，别把它当失败**：这台机器上 `api.nuget.org` 的 V3 一律 302 到 `nuget.azure.cn` 镜像，`www.nuget.org` 不提供 V3 入口，而镜像明显更滞后——QuickId 在 globalcdn 已经 200 且内层哈希一致时，镜像的 `v3-flatcontainer/quickid/index.json` 仍返回 `BlobNotFound`。于是 `dotnet restore` 只会报"找不到包"，那测的是镜像而不是发布结果。定案面因此固定在两处：推送侧的 `Created`/`Conflict`，与源站 CDN 的 200 + 内层哈希。

**发布面的第二道核对（这次靠它抓到缺口）**：二十七颗自身字节完好，但按 nuspec 逐颗探依赖时发现 `QuickId 11.0.0` 根本不在画廊——`Motte.QuickSql`/`Motte.Identity`/`Motte.AuditLogging` 及下游共**七颗**因此还原失败（NU1101）。包内哈希比对查不出这种缺口，它只看已上传的字节，不看依赖是否可解析；**定案证据必须再加一条：按 nuspec 把每条依赖 ID+版本探一遍 globalcdn**。处置：`QuickId 11.0.0` 同日补发（推之前先审——Release 零警零错、自带 16 条用例全绿，重打的包与 11 月 13 日那颗内层 `QuickId.dll`/`QuickId.xml`/nuspec 逐文件 SHA256 相同，差的只是 zip 时间戳），第 22 轮（约 22 分钟）globalcdn 转 200 且内层哈希一致，此后 29 条依赖 **unresolvable=0**。`QuickId` 这个 ID 同样没被平台预留：全新 ID 是否可用，照旧只有推一颗才知道。

没有采纳的另一条路是把雪花生成收进 `Motte.Core`——全仓只有 `src/Motte.QuickSql/QuickIdGenerator.cs` 一处用到它（`new SnowflakeIdGenerator(workerId)` + `NextId()`），收编代价其实很小，但那样框架就自带一套与 QuickId 同源的雪花实现，两个 epoch 一旦不同，跨系统的 id 语义就分叉了。

同一条核对顺带抓到 README 写错了一颗包名：装 PostgreSQL 驱动是 `QuickSql.Providers.PostgreSql`，不是 `QuickSql.Providers.Postgre`（后者 404）。**给用户看的包名也必须探通**，工程目录名与包 ID 只差一个字母时，肉眼是查不出来的。

## 5. 参考 ABP 的业务模块设计

模块组织参考 [ABP 模块化设计](https://abp.io/docs/latest/framework/architecture/modularity/basics) 的核心思路：以独立模块封装能力、显式声明依赖、分离业务层与基础设施、通过模块生命周期组合成应用。HTTP API 命名参考 ABP 的 [Auto API Controllers](https://abp.io/docs/latest/framework/api-development/auto-controllers)：它是 `AspNetCore.Mvc`/`HttpApi` 集成中的 API 暴露能力，不是名为 `DynamicApi` 的独立 ABP 模块。Motte 采用 Minimal API endpoint 生成，故以 `Motte.AspNetCore.HttpApi` 命名，不照搬 `Mvc` 包名。这里只借鉴架构原则，不复制 ABP API、容器实现或完整框架范围；模块运行于同一个进程，不按模块拆成微服务。 逐个框架模块对应参考哪些 ABP 页面、借什么、明确不借什么，见 §5.7 对照表。

### 5.1 模块声明与组合

每个框架/业务模块有一个模块入口类，声明模块元数据、依赖和生命周期配置。示例（类型名与 §3.2 的实现一致）：

```csharp
[DependsOn(
    typeof(OrdersHttpApiModule),
    typeof(OrdersQuickSqlModule),
    typeof(MotteAuthenticationJwtModule))]
public sealed class OrdersHttpApiHostModule : MotteModule
{
    // 仓储、handler、contributor 由约定扫描登记（§3.4），模块通常不需要 ConfigureServices。
    public override void ConfigureServices(MotteModuleContext context)
    {
        // 只在这里写非约定的注册：宿主自定义选项绑定、覆盖默认实现等。
    }

    public override ValueTask OnApplicationInitializationAsync(
        MotteApplicationContext context,
        CancellationToken cancellationToken)
    {
        // 仅用于需要显式启动/停止的组件；一般业务服务放在 DI scope 中。
        return ValueTask.CompletedTask;
    }
}
```

`DependsOn` 是显式、可静态分析的模块依赖，而不是通过程序集名字猜依赖。Host 只需指定根模块；模块系统递归收集依赖并验证无环，然后按拓扑序配置和启动。可选 provider（RabbitMQ、S3/OSS、短信）由 Host 显式选择，不能因为模块依赖关系而静默连接外部服务。

框架基础设施模块（Security、Identity、Authentication、Authorization、MultiTenancy、Data、Uow、Caching、Localization、EventBus、BackgroundJobs、AuditLogging、Settings、BlobStoring、Sms，以及按需的 AspNetCore.Crypto/SignalR）也遵循相同的模块契约。`Motte.Security` 只承载当前用户与主体/声明约定；用户数据归 Identity，令牌协议归 Authentication，权限判定归 Authorization。`Motte.Data` 的边界参考 ABP 的 [Data Filtering](https://abp.io/docs/latest/framework/infrastructure/data-filtering) 和 [Data Seeding](https://abp.io/docs/latest/framework/infrastructure/data-seeding)：它定义 provider-neutral 数据过滤/种子数据契约，`Motte.QuickSql` 负责接入 QuickSql ORM。UoW 单独定义跨入口（HTTP、job、consumer）的作用域和提交/回滚语义，QuickSql 的事务/session 实现由 `Motte.QuickSql` 提供，参考 ABP 的 [Unit of Work](https://abp.io/docs/latest/framework/architecture/domain-driven-design/unit-of-work)。缓存抽象参考 ABP 的 [Caching](https://abp.io/docs/latest/framework/fundamentals/caching)：`Motte.Caching` 不绑定 Redis，`Motte.Caching.QuickRedis` 仅在需要跨实例缓存时接入。`Motte.Localization` 负责资源与回退，ASP.NET Core 请求文化集成作为 `Motte.AspNetCore` 的一部分。其他 provider 与核心抽象分离，例如 RabbitMQ、MinIO、阿里云 OSS 和短信 provider 不进入领域模块。

### 5.2 业务模块分层

以 `Orders` 为例，建议按 ABP 常见分层语义组织项目。小型模块可合并程序集，但命名和依赖方向保持清晰：

```text
Acme.Shop.Orders.Domain.Shared             稳定常量、枚举、权限/设置定义、跨层共享类型
Acme.Shop.Orders.Domain                    聚合、实体、值对象、领域规则、本地领域事件、仓储契约
Acme.Shop.Orders.Application.Contracts     应用服务接口、请求/响应 DTO、权限声明、集成事件契约
Acme.Shop.Orders.Application               用例编排、应用服务实现、验证与映射调用
Acme.Shop.Orders.QuickSql                  QuickSql 实体契约、仓储实现、模块数据访问装配
Acme.Shop.Orders.HttpApi                   模块专属 endpoint/HTTP metadata（动态 API 可减少手写内容）
Acme.Shop.Orders.HttpApi.Client            可选；仅需要模块远程 typed client 时添加
Acme.Shop.DbMigrator                       推荐；应用级 schema/数据迁移与种子入口（本地小应用可合并）
Acme.Shop.Orders.HttpApi.Host              应用级组合根；组合该应用实际启用的业务模块/provider
```

`Domain.Shared` 不放可变业务状态或数据库实体；`Application.Contracts` 面向应用/API 边界，不能引用 `Domain` 实体。模块迁移由统一部署入口负责排序与执行，不在 Web Host 每次启动时无条件对生产库执行破坏性 schema 修改。

### 5.3 依赖方向与模块协作

依赖方向（箭头左侧项目引用右侧项目）：

```text
Acme.Shop.Orders.Domain                 -> Acme.Shop.Orders.Domain.Shared
Acme.Shop.Orders.Application.Contracts -> Acme.Shop.Orders.Domain.Shared
Acme.Shop.Orders.Application           -> Acme.Shop.Orders.Application.Contracts + Acme.Shop.Orders.Domain
Acme.Shop.Orders.QuickSql              -> Acme.Shop.Orders.Domain (and repository contracts)
Acme.Shop.Orders.HttpApi               -> Acme.Shop.Orders.Application.Contracts
Acme.Shop.Orders.HttpApi.Host          -> Acme.Shop.Orders.HttpApi + Acme.Shop.Orders.QuickSql + selected providers
```

依赖约束：

- `Domain` 只依赖本模块 `Domain.Shared` 和共享内核；仓储接口定义在领域/应用抽象边界，由 `Orders.QuickSql` 实现。
- `Application.Contracts` 不引用 `Domain`、QuickSql 或 ASP.NET Core Host/runtime；如需 endpoint metadata，可引用 `Motte.AspNetCore.HttpApi.Abstractions`，使用无 MVC runtime 依赖的 route attributes。policy declaration 通过 `Motte.Authorization.Abstractions` 使用 `Microsoft.AspNetCore.Authorization` 包中的 `AuthorizeAttribute`；`Motte.Authorization` 提供 policy provider/handlers，HTTP Host 使用标准 Authorization middleware。
- `Application` 使用本模块契约与领域模型执行用例；跨模块同步调用只依赖对方公开的 Application Contracts。
- `Orders.QuickSql` 实现持久化契约；不得把仓储实现或 ORM 实体暴露给其他模块。
- `HttpApi` 暴露模块 API，可调用 Application；`HttpApi.Client` 是跨进程消费者需要时才提供的适配器，单体内部调用不绕 HTTP。
- 根 Host 负责模块发现、provider 选择与组合。具体应用只依赖实际启用的业务模块和 provider。
- 跨模块领域规则通过明确的应用契约协作；跨模块/跨进程最终一致的事实通过集成事件和 Outbox，不直接改写对方表。

### 5.4 仓储、QuickSql 上下文、数据库迁移与种子数据

#### 自定义仓储注册

- 仓储接口放在领域层（或该模块公开的领域契约中），只表达聚合根加载/保存和有业务意义的查询；实现放在模块的 `.QuickSql` 项目。不要让 Application 直接引用 `QuickSqlOrm` 或其他模块的仓储实现。
- 框架不强制所有实体都创建一个仓储，也不默认加一套复杂的通用仓储继承树。常见 CRUD 可由已选的通用仓储实现承担；有复杂查询、聚合加载、并发更新等需求时再定义自定义接口。
- 实现按 §3.4 的约定自动注册，默认 Scoped；一个模块不重复注册 ORM：

```csharp
[DependsOn(
    typeof(OrdersDomainModule),
    typeof(MotteQuickSqlModule),
    typeof(MotteDataModule))]
public sealed class OrdersQuickSqlModule : MotteModule
{
    // 仓储、typed context、schema contributor、seed contributor 都由约定扫描登记，
    // 模块只在需要覆盖生命周期或注册非约定类型时才写 ConfigureServices。
    public override void ConfigureServices(MotteModuleContext context)
    {
        context.Services.AddScoped<OrdersReadOnlyQueryService>();
    }
}
```

上面 `IQuickSqlSchemaContributor` / `IDataSeedContributor` 是框架拟定的模块契约名。注册走 §3.4 的约定扫描：启动期一次完成，验证重复/缺失实现并输出登记清单；AOT 档位为预留（§12.2），启用时由源生成器产出同一批显式服务描述符，两条路径结果必须一致。
`IQuickSqlSchemaContributor` 属于 QuickSql 集成边界；`IDataSeedContributor` 属于 provider-neutral Data 契约。业务 `.QuickSql` 模块只引用自己需要的这两项能力。

仓储边界示例：

```csharp
// Orders.Domain
public interface IOrderRepository
{
    ValueTask<Order?> FindByNumberAsync(string number, CancellationToken cancellationToken);
}
```

`Orders.QuickSql` 中的 `OrderRepository` 实现该接口，通过构造函数接收 `OrdersDbContext` 并使用 QuickSql 查询链；具体查询实现不泄漏到 Application。真实仓储必须传递取消令牌，并按聚合边界实现加载/保存。

#### 数据库上下文和 QuickSqlOrm 注册

QuickSql 的 DI 组装根是 `QuickSqlOrm`，其生命周期为 Scoped；QuickSql 的 `DbContext` 是带独立 ChangeTracker 的会话/工作单元，不是 EF Core `DbContext`（详见 [QuickSql DI 注册](../../sql/docs/quicksql/01-installation-and-connection.md) 与 [DbContext/跟踪说明](../../sql/docs/quicksql/09-dbcontext-and-tracking.md)）。模块可以定义一个薄的 typed context 暴露本模块的 `DbSet<T>`：

```csharp
public sealed class OrdersDbContext(QuickSqlOrm orm) : QuickSql.DbContext(orm)
{
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderLine> OrderLines => Set<OrderLine>();
}
```

`Motte.QuickSql` 在 Host 组合阶段调用 QuickSql `AddQuickSqlOrm(...)` 一次，为请求/作业 scope 提供同一个 scoped `QuickSqlOrm`；每个模块仅注册自己的 typed context 和仓储。QuickSql `AddQuickSqlOrm` 的 `AfterBuild` 用于按 scope 装配当前租户过滤器、软删除和 AOP，不用它重复注册 ORM。typed context 也必须 Scoped，不能 Singleton，也不能跨并发任务共享。

同一数据库目标的多个模块可共享 scoped `QuickSqlOrm`，UoW 对实际参与的 typed contexts 按序 `SaveChanges`，并在实现中验证是否通过 QuickSql session-pinned transaction 实现一个数据库内的原子提交。各 context 有各自的 ChangeTracker，因此不能假设两个模块 context 自动共享实体身份映射。若一个业务用例需要跨模块原子写入，应由 UoW 显式 enlist 所有上下文；没有验证该行为前，不承诺原子性。

一个 ORM/数据库目标对应一个 provider。QuickSql 的 `Clusters` / `[DataSource]` 适合同 provider 的静态多集群；按租户工厂选连接串时，不能与 `Replicas` / `Clusters` 混用。QuickSql 当前的 `AddQuickSqlOrm` 不是命名/Keyed 注册 API；重复调用不会自动得到可按模块名称解析的 ORM。v1 默认限制为一个 provider，需多数据库时只在同 provider 路由能力覆盖范围内使用 clusters。确有不同 provider/路由策略需求时，先在框架增加显式 named ORM factory/context 与各自 UoW，再作为不同事务边界管理；未实现前不宣称支持混合 provider。

#### 多模块结构迁移

QuickSql 当前提供 CodeFirst `SyncStructureAsync`（详见 [结构同步说明](../../sql/docs/quicksql/13-schema-sync.md)），但它是“把实体契约与现有结构对齐”，不是版本化 migration 系统：没有迁移 diff CLI、版本表或自动回滚；不会删列；DDL 失败时部分语句可能已生效。因此模块不得在 Web Host 启动时各自同步 schema。

每个 `.QuickSql` 模块提供实体清单/SchemaContributor；应用级 `Acme.Shop.DbMigrator` 组合实际启用的全部模块，按模块依赖排序，按数据库目标分组后一次性登记所有实体并执行 schema sync。QuickSql 的实体注册表是惰性的，同步前要将该目标涉及的实体登记进 ORM schema registry。所有模块共用一个数据库时只生成/执行一份汇总 schema；模块使用不同目标时，每个目标单独生成报告/脚本，不能把 SQL 发到错误数据库。

模块 contributor 在 ORM 的实体注册表上显式登记实体，例如调用 `orm.Schemas.Contract<Order>()`；所有 contributor 完成后再调用 `orm.SyncStructureAsync()`，避免只同步到首次业务查询碰巧触及的实体。此步骤保证 schema sync 知道模块的实体类型，但不等于自动聚合多个程序集的 QuickSql source-generated lookup。

`IQuickSqlSchemaContributor` 可采用简单的同步注册契约，例如 `void RegisterEntities(QuickSqlOrm orm)`；实现只登记本模块实体，不持有连接、不执行 DDL，也不负责决定目标数据库。数据库目标由 DbMigrator 的受控配置确定。

QuickSql 普通 `AddQuickSqlOrm` 使用运行时实体注册表；`AddQuickSqlOrmAotSafe` 则要求一个覆盖所有模块实体的 `GeneratedEntityLookup`，不接受每模块各自孤立的 lookup。若框架启用 G1/AOT 注册路径，须由应用组合生成器产出唯一的聚合 lookup，再传给 AOT-safe 注册入口；QuickSql 当前没有内建的多模块 lookup aggregator。未实现聚合器前，使用普通 JIT 注册路径，不得把“每个模块各自生成了 metadata”误当成 AOT 已接通。

- QuickSql `SchemaSyncPolicy.Script` 只生成建表 DDL，不连接现有数据库做逐列 diff；适合空库 bootstrap，不能当作现有生产库的自动迁移脚本。
- 本地开发/测试由独立 migrator 显式调用 `SyncStructureAsync()`，可使用 `SchemaSyncPolicy.Execute`；不要让生产 Web Host 启动时自动执行 DDL，也不要靠 `ForceSchemaSync` 绕过闸门。
- 对已有生产结构，使用与目标库结构一致的隔离副本，在单独的 Development migrator 配置下执行结构比对，审查 `SchemaSyncResult.DdlStatements`、`Refused`、`NotJudged` 后，再由 DBA/发布流水线应用批准的 DDL。不得直接把生产连接串交给自动执行流程。
- 需要数据变换、删列/改主键或其他破坏性变更时，由所属模块提供有序、版本化的 SQL migration 文件/步骤，在独立 DbMigrator 中按数据库目标执行并记录模块、版本、校验和。不要把此能力伪装成 QuickSql 已有功能；迁移的记录和执行结果要能安全重跑/恢复。
- 多租户 DatabasePerTenant 模式下，迁移由租户开通/升级任务逐库执行，保存每个租户/数据库的目标版本和失败状态；禁止普通请求连接时隐式建表。迁移跨库逐个执行，部分成功后可续跑，不宣称多库原子事务。

已实现的可重跑入口（2026-12-04）：`Motte.QuickSql.MotteDbMigrator.RunAsync(services, options, ct)`，返回 `MotteMigrationReport { SchemaSynced, Executed, Skipped }`。

```csharp
// Program.cs：迁移是一次性入口，不挂在 Web Host 启动路径上
if (args.Contains("migrate"))
{
    var report = await MotteDbMigrator.RunAsync(app.Services, new MotteMigrationOptions
    {
        TenantTargets = [null],           // 默认只种 host；租户目标要显式列出
    });
    Console.WriteLine($"seeds={report.Executed.Count} skipped={report.Skipped}");
    return;
}
```

执行形状：`options.SyncSchema` 先跑一次 `MotteQuickSqlSchema.SyncStructureAsync`（登记全部 contributor 实体再同步），随后按 `TenantTargets` × 贡献者清单逐个执行——**每个贡献者一个 DI scope、一个工作单元**，`DataSeedRunner` 只在版本记录与本次种子数据同事务提交后才算完成。因此进程被中途杀掉只会丢掉正在跑的那一个贡献者：下一次重跑从它继续，已完成的既不重复也不漏（`MotteDbMigratorTests` 用"第二个贡献者抛异常"钉住这条）。基线贡献者（无 Version）每次都会再跑，按 §11 的规则自己保持幂等。版本记录带 `TenantId`（host 行为 null）并把它算进主键哈希，所以共享库上后开通的租户同样会跑自己那一遍；一个全局记录会把这件事报成“已经做过”。

租户目标在使用前先从 `ITenantStore` **水合成 `TenantInfo`**，并且顺序是"先设上下文、再解析 scope 里的服务"：连接路由读的是 ambient `TenantInfo.IsSharedDatabase`，而 `ICurrentTenant.Change(long?)` 造出来的记录不带存储模式，按裸 id 切换会让 `DatabasePerTenant` 租户的种子（连版本记录一起）写进主机库还报成功；ORM 又是在解析那一刻定连接的，先解析后切租户等于白切。没有登记该租户时当场抛错，不做"大概都在共享库"的猜测；完全没有 `ITenantStore` 时才退回合成记录（此时所有租户同库，语义成立）。**尚未验证的部分**：真正的多库路由（每个租户一条不同连接串）没有用例覆盖，这里只测了"贡献者看到的租户上下文正确"与"未登记目标被拒"。

一个 scope 只允许一个工作单元是刻意的（见 `MotteQuickSqlUnitOfWorkManager`）：QuickSql 的会话事务在 ORM 实例上钉位，环境槽位是 AsyncLocal，只有把 Begin 放到独立执行流才不会污染调用帧；跨库并行迁移请各库用自己的 scope 与执行流。版本存储 `MotteQuickSqlDataSeedVersionStore` 由 §3.4 的约定注册（`IDataSeedVersionStore` 名字不匹配，用 `[MotteRegisterServices(Services = …)]` 声明），模块里不再手写 `AddScoped`。

**SQL 文件级版本化 migration（已实现）**。`IMotteSqlMigrationContributor` 声明一个模块自己的有序脚本历史，`AddMotteSqlMigrations<TModule>()` 从程序集的嵌入资源读（命名约定 `{RootNamespace}.Migrations.{Version}__{name}.sql`，从磁盘读对单文件发布没有意义），也可以直接登记代码构造的历史。`MotteSqlMigrationRunner` 在 `MotteDbMigrator` 里排在 schema 之后、种子之前，**每个目标库各跑一遍**（运行行就落在它描述的库里，租户自带库时不会由宿主库的成功掩盖）。

- **版本排序按段做数值比较**：`2` 在 `10` 前。纯字符串排序会把 `10` 排到 `2` 前面，等于按作者没想的顺序改库。
- **脚本与其运行行同事务提交**，中断后从第一条未提交的脚本继续，已应用的不会重跑。事务性 DDL 的支持面按库不同：PostgreSQL / SQL Server / SQLite / 虚谷 / OceanBase(Oracle 模式) 失败即回滚，**MySQL 的 DDL 隐式提交**——那条脚本失败时可能已部分生效，所以脚本要写成可重复执行，而校验和保证这种偏差看得见而不是被掩盖。
- **校验和不符直接拒**（`MotteSqlMigrationException`，消息带 contributor、version 与两个 checksum）：改一段已经跑过的历史脚本是部署事故，不是迁移。哈希按换行归一化算，跨平台 checkout 不算改动。
- 同一 contributor 内重复版本号、库里同一版本有多条运行行，同样是拒；不同模块各自有 `0007` 是正常，所以运行行的主键是 contributor+version 的哈希。
- 失败信息分两层：runner 说清哪条脚本失败（带原始错误），migrator 补上停在哪个租户库。`MotteSqlMigrationException` 这类"必须修历史"的错误原样上抛，不再套一层。

8 个用例覆盖：顺序（1,2,10）、重跑不再应用、改脚本被拒、失败脚本不留半份（表与运行行一起回滚，去掉该条后重跑从它继续）、重复版本被拒、嵌入资源按约定读取、CRLF 不影响校验和。

#### 模块种子数据初始化

参考 ABP Data Seeding 的模块贡献方式，但只保留项目需要的契约：模块通过 `IDataSeedContributor` 提供初始角色/权限、必要默认设置或业务必需的参考数据；`Motte.Data` 定义契约，QuickSql 适配器负责在已完成 schema 初始化后调用贡献者。

`DbMigrator` 在数据库结构可用后创建 scope，设置明确的系统执行主体和 tenant context，再按模块依赖顺序运行 contributors。种子写入必须幂等（以稳定业务键判断，不靠每次启动盲目 INSERT），默认值不得覆盖管理员已修改的数据；不同租户的种子显式使用目标 tenant scope。大规模初始化采用可观测的批处理与断点，而非一个无界事务。

种子分为“可安全重复执行的基线数据”和“只执行一次的版本化数据修复”。后者记录模块/种子版本和执行结果；失败应使迁移任务失败并可重试，不在 Web Host 每次启动时静默吞掉。密钥、初始管理员密码和环境专属凭证通过安全部署流程注入，不硬编码在种子代码中。

**默认仓储（参考 ABP，已实现）**。`IRepository<TEntity, TKey>` = `IReadOnlyRepository<,>` + `IBasicRepository<,>`；`MotteRepositoryConventionExtension` 在扫描后遍历每个会话的 `DbSet<T>` 属性，为实现了 `IEntity<TKey>` 的实体发布 `IRepository`/`IReadOnlyRepository`/`IBasicRepository` 三个契约（Scoped，指向 `MotteRepository<TDbContext, TEntity, TKey>`），TryAdd 语义——宿主或模块写过一行就以那行为准（用例 `ExplicitRegistrationWinsOverTheConvention`）。应用服务只注入契约，不再自己摸会话，这就是 ABP 的 AddDefaultRepositories 口径。

四处刻意偏离 ABP，都因为 QuickSql 不是 EF Core：

- **排序传字符串**（`"Title desc, Id asc"`），不接 `Func<IQueryable<T>, IOrderedQueryable<T>>`：QuickSql 的查询是表达式链，没有 `IQueryable` 实现可交给调用方。需要更强表达力时用 `Query()` 拿 `IQuery<TEntity>` 自己串——这颗口就是 ABP 的 `GetQueryable()/WithDetails()` 的对应物。
- **没有 `includeDetails`**：导航包含是每查询的知诀，仓储层无法泛化决定；要显式加载就在 `Query()` 上 `Load(...)`。
- **`IRepository<TEntity>` 是「不带键」的单泛型别名，不是 ABP 的 object 键版**：ABP 让 `IRepository<TEntity> : IRepository<TEntity, object>`，键以 `object` 进出——装箱之后 `long` 与 `int` 的相等判断静默失效，ORM 参数类型也与列不再一致。Motte 保住注入的顺手（`IRepository<Order>` 可直接注入），但形状是去掉按键的成员：写操作按实例、列表/计数/`Query()` 都在，`GetAsync(key)` 仍走 `IRepository<TEntity, TKey>`。键类型只从 `IEntity<TKey>` 上取，没有键声明的实体一律不发仓储（用例断言 `RepoLoose` 不在登记报告里）。
- **硬删不开放**：QuickSql 的删除链不暴露「只跳过软删过滤器」的口子（`IDelete<T>` 只有 `Where/SplitTable`），置标志是它的改写语义；真要清行是 §11.7 保留清理在跨租户会话里做的事，不在仓储上开一个实现不了的成员。

语义与框架既有规矩咬合的地方（各有用例）：读写一律走会话的跟踪集，所以强制租户过滤、软删改写、审计戳、乐观并发、实体变更行全部继续生效；`autoSave: false` 且开着工作单元时写入挂在单元上（仓储会把自己所属的会话 `Enlist` 进去，否则挂起的改动会在提交时被丢掉——这条是测试逼出来的），没有工作单元则立即保存；`GetAsync` 找不到抛 `MotteEntityNotFoundException`（消息只说实体与键，不说租户或软删，避免把边界信息泄露给请求方），`FindAsync` 返回 null；`UpdateAsync` 先取 `Entry` 让未跟踪实例当场被库拒绝，而不是写空一份或复制一行。框架自身的实体也声明了 `IEntity<TKey>`（`MotteUser`/`MotteRole`/`MotteUserRole`/`MottePermissionGrantRow`/`MotteRefreshToken`/`MotteSettingRecord`/审计根行/`MotteIdempotencyRecord`/`MotteDataSeedVersion`/`MotteSqlMigrationRun`），所以宿主可以按 ABP 的习惯注入 `IRepository<MotteUser, long>` 扩展身份查询，而不用绕开租户过滤与审计戳去摸会话。键列不是 `Id` 的表（如保留租约以 `Name` 为主键）刻意不实现 `IEntity<>`：那个接口承诺的是一个名为 `Id` 的单一主键，硬套会让默认仓储的按键方法指错列。用例 `FrameworkEntitiesPublishRepositoriesToo` 钉住这条。，聚合需要额外方法时按 ABP 的习惯继承默认实现。

**ORM 可由配置注册**：`Motte:QuickSql` 里给出 `DbKind` 与 `ConnectionString`（或 `ConnectionStringName` 指向 `ConnectionStrings:`），`MotteQuickSqlModule` 就完成注册，常规部署不再写任何数据访问代码；`SchemaSync` / `ForceSchemaSync` / `CommandTimeoutSeconds` 同样可配。命名了 `DbKind` 却没给连接串时在组合期报错，而不是让几层之外的 QuickSql 抛“连接串为空”。宿主自己调用 `AddMotteQuickSqlOrm(...)` 时以宿主为准——模块只在尚无人注册 `QuickSqlOrm` 时才补。仍留在代码里的是只有代码能产出的东西：`IMotteEntityTypeCreatedHandler`、软删除谓词、每实体的 `ConfigureContract`。

### 5.5 对象映射

对象映射负责 DTO、命令模型、领域对象及响应模型之间的显式转换，不代替领域行为，也不应让外部输入任意覆盖实体字段。

- 映射关系显式声明并优先由源生成器生成强类型实现；生成器对缺失映射、不可访问成员和不兼容类型给出编译诊断。
- 复杂映射可用手写 mapper；不提供运行时反射扫描/`Reflection.Emit` 的隐式回退，避免不可预期的启动成本与 AOT 问题。
- Create/Update 请求只映射允许客户端写入的字段；聚合标识、租户、创建者、权限状态等由服务端上下文或领域方法维护，禁止“整 DTO 覆盖实体”。
- 读侧大结果集优先通过 QuickSql 支持的投影直接取 DTO 所需列，避免先完整物化实体再逐行映射。QuickSql 查询不是 `IQueryable<T>`，不以 AutoMapper `ProjectTo` 作为框架查询方案；需要自定义投影时用 QuickSql 支持的投影或手写查询适配。
- 映射执行不承担验证、授权、数据库持久化或隐式副作用；映射规则应可单测并保持确定性。
- `Motte.ObjectMapping` 提供 `IMotteObjectMapper<TSource, TDestination>` 和 `AddMotteObjectMapper<TSource, TDestination, TMapper>` 显式 scoped 注册；同一源/目标类型重复注册会在装配时失败。
- `Motte.ObjectMapping.Mapperly` 集成稳定版 Riok.Mapperly 源生成器及 Motte mapper 注册生成器，生成 mapper 的强类型实现和 `Add{Assembly}ObjectMappers()` 注册扩展。应用模块调用一次生成的扩展即可注册当前编译中的 mapper；同一编译内重复源/目标类型在编译期报错（`MOTTEMAP002`），不做运行时扫描；**跨程序集**的重复编译期看不出来（每个编译只看得见自己的语法树），仍由 `AddMotteObjectMapper` 在组合期拒绝。**生成的类型与方法带程序集名**（`Add{Assembly}ObjectMappers()`）：固定名等于把同一个符号发进每个模块，宿主引用两个带 mapper 的模块后调用点同时匹配两个扩展方法、编译器拒绝选择（CS0121），唯一出路是 extern alias。按程序集命名的代价是每个模块各调一次自己的入口，换来的是冲突不可能发生、报错信息直接指向该改哪儿。

```csharp
[Mapper]
public partial class CreateUserMapper : IMotteObjectMapper<CreateUserRequest, UserResponse>
{
    [MapperIgnoreSource(nameof(CreateUserRequest.IsAdministrator))]
    [MapperIgnoreTarget(nameof(UserResponse.IsAdministrator))]
    public partial UserResponse Map(CreateUserRequest source);
}

public override void ConfigureServices(MotteModuleContext context)
    => context.Services.AddMyModuleObjectMappers(); // 名字带当前编译的程序集名
```

### 5.6 数据验证

验证分层，避免将传输格式检查和领域规则混为一谈：

1. **输入/契约验证**：请求 DTO 的必填、长度、范围、格式等，在应用服务执行前验证并返回结构化字段错误。
2. **应用用例验证**：依赖当前用户/租户或数据库状态的检查（如目标资源是否存在、操作者是否可变更）在应用服务/授权策略执行。
3. **领域不变量**：聚合在创建/变更时自行维护业务状态合法性；不能只依赖 HTTP 验证器，因为同一用例也可能由 job 或消息调用。
4. **持久化契约校验**：QuickSql 的实体契约/生成验证用于实体元数据和数据写入形状等约束，不等于应用请求 DTO 的完整业务验证，也不能取代领域不变量。

`Motte.Validation` 提供有类型的验证器/执行服务、DataAnnotations 默认实现及结构化错误。DataAnnotations 适配器递归验证嵌套对象和集合，并用点号/索引生成稳定成员路径（如 `Address.City`、`Items[0].Name`）；循环对象图只沿当前递归路径去重。动态 API 在调用应用服务前验证 route/query/body 输入参数，跳过 `CancellationToken` 和 `[FromServices]` 依赖。跨字段或依赖服务的规则通过有类型的自定义 validator 实现。第三方验证库可做可选适配器，不应成为 Core/Domain 的强制依赖。ASP.NET Core 异常处理器将 `MotteValidationException` 映射为统一 400 envelope；验证消息必须是安全、面向用户的内容，验证失败不得静默忽略或转换成成功响应。

### 5.7 ABP 对照表

"参考 ABP"落到具体模块上是什么：先看下面这些页面与开源源码（OSS 模块源码在 `github.com/abpframework/abp`，Pro 模块只能看文档），再定 Motte 的接口。命名一律 `Motte.*`，**不引用任何 ABP NuGet 包**（见 §1"明确不做"）。

| Motte 模块 | ABP 参考（docs/latest 下路径） | 借什么 | 明确不借 / 差异 |
| --- | --- | --- | --- |
| `Motte.Core`（模块化） | `framework/architecture/modularity/basics` | 模块声明、依赖图拓扑、Pre/Post 配置与初始化阶段 | 不借 `IocManager` 抽象层，直接用 Microsoft DI |
| 约定注册（§3.4） | `framework/fundamentals/dependency-injection` | `TryAdd` 语义、开放泛型默认仓储、"显式注册优先" | 不做全 AppDomain 扫描；扫描根由宿主限定，AOT 才可预测 |
| `Motte.AspNetCore`（envelope/异常） | `framework/fundamentals/exception-handling` | 错误码目录、状态映射、"是否把细节给客户端"的开关语义 | 不引 ABP 异常中间件；错误码目录自建 |
| `Motte.AspNetCore.HttpApi` | `framework/api-development/auto-controllers`、`api-development/versioning` | 约定路由与动词推断、版本来源与弃用策略 | ABP 走 MVC Controller feature provider；本框架编译期生成 Minimal API endpoint |
| `Motte.Uow` / `Motte.QuickSql` | `framework/architecture/domain-driven-design/unit-of-work` | 作用域、事务传播、失败不掩盖原始异常 | ABP 建在 EF Core 上；QuickSql 是 session-pinned 事务，跨 async 帧语义不同 |
| `Motte.Data`（过滤/软删/种子） | `framework/infrastructure/data-filtering`、`framework/infrastructure/data-seeding` | 过滤器与软删契约、种子幂等与"只跑一次"的区分 | 租户过滤器 mandatory、不可禁用（ABP 的 MultiTenancy 过滤可关） |
| `Motte.Security` | `framework/fundamentals/current-user` | 只读已认证 identity 的纪律 | 不引 ABP Security 包，`ICurrentUser` 不查用户库 |
| `Motte.Authorization[.Abstractions]` | `framework/fundamentals/authorization`、`authorization/resource-based-authorization`、`modules/permission-management` | 权限定义/分组/层级、policy provider、值 provider 分档、资源级授权 | 不做 feature/edition；管理员绕过必须显式且留审计事件 |
| `Motte.MultiTenancy[.Abstractions]` | `framework/architecture/multi-tenancy`、`modules/tenant-management` | 解析优先级、成员校验、共享库/独立库混合策略 | 不借 ABP 租户 Features 系统 |
| `Motte.Identity` | `modules/identity`、`modules/account` | 用户/角色/授予/锁定/安全戳的字段与状态机 | **不依赖 ASP.NET Core Identity**（ABP 依赖）；散列用 PBKDF2 |
| `Motte.Authentication.Jwt` | `modules/openiddict`、`modules/identity-server`（仅对照） | token 生命周期与撤销思路 | 不做完整 OAuth Authorization Server，不引 OpenIddict |
| `Motte.EventBus.Abstractions` / `.Local` | `framework/infrastructure/event-bus/local` | 本地事件订阅注册、失败传播、与 UoW 的时序关系 | 分布式总线属 Phase 5；集成事件走 Outbox |
| `Motte.EventBus.RabbitMq` / Outbox | `framework/infrastructure/event-bus/distributed`、`event-bus/distributed/rabbitmq` | topology、retry/DLQ、幂等消费思路 | at-least-once + Inbox 去重，不宣称 exactly-once |
| `Motte.AuditLogging` | `framework/infrastructure/audit-logging`、`modules/audit-logging` | 四层审计对象、contributor、参数级 `[DisableAuditing]` 屏蔽 | 三点差异见 §11.1.1（响应体、同事务、失败抛出） |
| `Motte.Settings` | `framework/infrastructure/settings`、`modules/setting-management` | 定义元数据、provider 链、覆盖顺序、敏感项处理 | 不替代 Host 配置与 secret 管理（§11.2） |
| `Motte.Caching[.QuickRedis]` | `framework/fundamentals/caching`、`fundamentals/caching/redis` | key 命名 / TTL / 版本失效约定、Redis 序列化边界 | 不用 `IDistributedCache` 抽象层；`IMotteCache` 直接含 hash/set/zset |
| `Motte.BackgroundJobs.QuickJob` | `framework/infrastructure/background-jobs` | job 记录、lease/重试/并发门语义 | 调度器用 QuickJob；持久 store 自研，RabbitMQ 不当 job store |
| `Motte.BlobStoring[.*]` | `framework/infrastructure/blob-storing`（memory/file-system/database/minio/aliyun 各页） | 容器抽象、provider 能力声明、签名 URL 与私有桶纪律 | 不引 ABP provider 包；MinIO 与 OSS 各写各的，不共享未验证的签名假设 |
| `Motte.Sms[.Aliyun]` | `framework/infrastructure/sms-sending` | provider 契约与实现分离、发送状态与回执处理 | 阿里云 provider 自研；号码/验证码脱敏 |
| `Motte.AspNetCore.SignalR` | `framework/real-time/signalr` | 连接鉴权、服务端生成 group key | 不假设 QuickRedis 可直接当 backplane |
| 可观测性（§12.3） | `framework/fundamentals/logging`、`infrastructure/correlation-id`、`fundamentals/timing` | correlation id 贯穿、时钟抽象要解决的问题 | 直接用 BCL `TimeProvider` 与 `Microsoft.Extensions.Logging`，不建 `Motte.Logging` / `IClock` |

对照时的三条纪律：

1. **借语义不借形状**：ABP 的接口名和类名不搬，只对齐"它解决什么问题、边界在哪、失败怎么表现"。
2. **栈不同就重做决策**：EF Core、ASP.NET Core Identity、`IDistributedCache`、MVC 这几处 ABP 的前提在 Motte 不成立，照抄等于把不适用的假设一起搬进来。
3. **差异写进文档**：与 ABP 不同的地方必须在对应小节留下原因，否则下一次会被当成"抄漏了"再改回去。

## 6. 动态 API 与 HTTP 管线

### 6.1 动态 API：运行时表现动态，编译时生成

框架的“动态 API”定义为：符合约定的应用服务方法不需要手写 Controller，由编译器生成 Minimal API endpoint 映射代码。不是使用运行时 `Reflection.Emit` 动态造 Controller。

源生成器扫描当前编译中的 `IApplicationService` 契约。首版通过 `[MotteRoute("GET", "/api/users/{id}")]` 声明路由，并生成按 consumer 程序集名区分的 Minimal API 扩展（例如 `Acme.Shop.Orders.HttpApi` 生成 `MapAcmeShopOrdersHttpApiApplicationEndpoints()`），避免不同模块程序集生成同名扩展：

- 显式 HTTP 方法和 route template、endpoint 名称及 `MapMethods` 注册代码。
- 用 `[FromRoute]`、`[FromQuery]`、`[FromBody]`、`[FromServices]` 标注参数绑定；未标注的参数（除 `CancellationToken` 外）会产生编译诊断。route placeholder 必须与 route 参数匹配，Body 参数最多一个；参数的编译期默认值会保留到生成的 handler。
- 生成 handler 在调用应用服务前通过 `IMotteValidationService<T>` 验证 route/query/body 输入，跳过服务依赖和 `CancellationToken`；验证错误走统一 400 envelope。
- `Task`、`Task<T>`、`ValueTask`、`ValueTask<T>` 返回值；普通结果包装为统一 envelope，`MotteResult<T>` 通过 `ToApiResult` 保留失败 HTTP status。
- 方法上的 `AuthorizeAttribute` / `AllowAnonymousAttribute` 元数据；Host 仍需配置并启用标准 ASP.NET Core Authorization middleware。
- 方法上的 `[MottePayloadProtection]` 元数据；生成器要求恰好一个 `[FromBody]` 参数，否则报告 `MOTTEAPI004`。Host 可选择性启用对应中间件。
- 编译期检查重复 HTTP method/route、无法绑定参数、非法 service method，并给出诊断。

服务实现仍由业务模块显式注册到 DI；生成器只暴露接口 endpoint，不自动实例化或注册业务实现。每个包含应用服务契约的 consumer compilation 单独生成扩展，Host 显式映射各业务模块生成的方法；首版只扫描接口上直接声明的路由方法，不做运行时程序集扫描。生成的 endpoint 提供默认服务 tag、envelope 成功/错误响应 metadata，以及 `[MotteApiOperation]` 自定义 tag、summary 和 description。`MapGroup` 约定和版本管理仍待实现。

端点路由优先通过显式属性声明；约定可以做快捷方式，但遇到歧义须在编译期报诊断。生成器不生成实体/DTO 反序列化器的替代品，不假定所有方法都支持 AOT。

API 版本解析和 endpoint metadata 归 `Motte.AspNetCore.HttpApi`；首个公开 API 发布前必须选择 URL segment、header 等版本来源并定义兼容/弃用策略。暂不为单一版本策略单独拆 API versioning 包。

### 6.2 请求管线建议顺序

```text
Forwarded headers / request limits
→ outer exception handler
→ correlation + tracing / routing
→ authentication (JWT)
→ tenant resolution and validation
→ authorization (permission policy)
→ ASP.NET Core rate limiter
→ request size limits are enforced by the server (Kestrel) before any of this
→ audit logging (request row, actions, changes)
→ optional Motte idempotency replay
→ inner Motte exception/envelope handler
→ generated endpoint + request DTO validation + scoped UoW
→ response mapping
```

按此顺序配置 `UseMotteRateLimiter()`（必须在 routing 后；使用主体 partition 时应在 authentication 后）、`UseMotteTenantResolution()`、`UseMottePayloadProtection()`、`UseMotteIdempotency()` 和内层 `UseMotteExceptionHandler()`。租户解析排在认证之后：令牌中的 tenant claim 只有在 principal 通过认证后才可信，客户端自选租户的成员校验同样需要已认证主体，放在认证前等于让未验证请求挑选数据边界。载荷保护先解密，使幂等摘要基于解密后的请求，并在响应回程加密已缓存的明文 envelope。内层异常处理器应位于幂等 middleware 内部，使 endpoint 的验证/业务错误也可重放；可在 routing 前另注册外层异常处理器，覆盖前置管线及幂等 provider 错误。认证/授权短路响应仍不加密。租户解析不信任任意请求头：只有 `DomainMappings` 里的受信域名可直接决定租户，header/query 候选必须先通过成员校验；被拒绝的候选返回 403，不会退回 host 作用域而扩大可见范围。

### 6.2.1 管线贡献者（已实现）

宿主只写一行 `application.UseMottePipeline()`，不再手工排 `Use...` 序列。每个自带 middleware 的包提供一个 `IMottePipelineContributor`：约定扫描登记它（`[MotteCollectionContract(Singleton)]`），`UseMottePipeline()` 按 `Order` 升序执行（`OrderBy` 稳定，同序保持注册序）。位置的唯一真值是 `MottePipelineOrder` 常量：认证 100 → 租户解析 200 → 授权 300 → 限流 400 → 载荷保护 500 → 审计 600 → 幂等 700 → 内层异常处理 800 → OpenAPI 900，间隔 100 以便宿主贡献者插到两个框架步骤之间。这与 §6.2 的因果一致：租户解析要读已验证主体里的 claim，载荷保护必须先解密幂等才有稳定摘要，审计要在主体与租户已解析、响应尚未写出时记录。

贡献者自己判断是否生效（`MottePipelineContext.IsEnabled(bool?, Type)` 三态开关 + 宿主是否注册了该服务），不生效就原样返回。**注册过 ≠ 配好了**：只要程序集被引用，约定扫描就会登记它的服务，而"服务已登记"与"服务的依赖能建起来"是两件事——审计 writer 需要 `QuickSqlOrm`，一个只引用不配库的宿主会在每个请求上抛解析异常。所以带存储依赖的步骤用 `IsResolvable` 在组合期探一次：宿主显式要求过（开关为 true）而建不起来，就在启动时报错说清缺什么；没要求过、只是程序集在路径上，则跳过并记一条 warning 说明少了哪一步、为什么少（沉默缺席会表现成"审计表一直是空的"，追查起来是一下午）。需要映射端点的贡献者通过 `context.MapEndpoints(...)` 登记，统一在全部贡献者跑完后应用；此时 `IApplicationBuilder` 不是 `IEndpointRouteBuilder` 会一次性报错并说明改法，而不是让每个贡献者各报一次。

**请求上限不在管线里，这是有意的**：`413 Request Entity Too Large` 由传输层在管线之前抛出，任何 middleware 看到它时请求体已经被拒收；管线上再设一层只会与 Kestrel 的 `MaxRequestBodySize` 打架（两处配置，其中一个必然失效），而端点级例外 ASP.NET Core 已有 `[RequestSizeLimit]`/`[DisableRequestSizeLimit]`。框架要做的是**别把这些属性丢掉**：动态 API 的元数据管道透传端点特性，宿主在服务器配置里定全局上限。并发上限同理交给限流（§6.7）与 Kestrel，不在这里重复。

**转发头与相关性（顺序 50 与 60，已在框架内）**。`ForwardedHeadersPipelineContributor` 默认不开：`X-Forwarded-*` 是客户端的请求头，不是传输层观测到的事实，一开就等于让调用方自选自己的来源地址——限流分区、匿名幂等分区、审计行的 `RemoteIp` 全都会跟着这个伪造值走。因此它要求宿主在 `Motte:AspNetCore:ForwardedHeaders` 里点名 `KnownProxies` 或 `KnownNetworks`（CIDR），一个都不点名却在组合期直接报错而不是"全信"；只有 `TrustAnyProxy`（开发机前没有反代）允许空名单，且必须显式写。`X-Forwarded-Proto/Host` 是另一个信任决定（应用 URL 与协议），默认不带，需要 `TrustSchemeAndHost`。不做这一步的后果是具体的：反代之后所有匿名流量共享同一个幂等分区与同一份限流预算。`CorrelationPipelineContributor` 在异常处理器之外采纳调用方给的 `X-Correlation-Id`（带换行或超过 128 字符的视为没给）、把它写进响应头，并让同一 flow 的每个组件读到同一个值——审计行、错误日志与客户端拿到的 id 不一致，正是支持工单无法回答的那一刻。

扫描未产出任何贡献者时（关掉约定扫描、裁剪/AOT 下 `Assembly.Load` 失败等），`UseMottePipeline()` 退回硬编码的六个框架步骤，此时卫星包的 middleware 会静默缺失——审计表一直空着、密文无人解密，而服务本身启动正常。因此框架步骤照常补齐，但只要被扫描到的贡献者集合里没有对应位置、而该位置所需的服务又确实注册了，就记一条 `LogWarning` 指名缺了哪一项（探测类型用程序集限定名，`Motte.AspNetCore` 不因此引用卫星包）。

### 6.3 统一响应与异常

成功响应使用明确、稳定的 envelope，例如：

```json
{
  "success": true,
  "code": "Ok",
  "message": "",
  "data": {},
  "traceId": "..."
}
```

失败响应沿用同一外层结构，包含稳定的业务/框架错误码与 `traceId`；验证错误可带字段错误列表。全局异常处理将已知异常映射为 HTTP 状态码与公开消息，未知异常返回通用 500 错误并记录完整异常。绝不返回堆栈、连接串、令牌、SQL 参数或其他敏感值。

HTTP status 仍需真实表达成功、未认证、无权、资源不存在、冲突、限流、服务不可用等语义；envelope 不可被用来把所有失败伪装成 200。OpenAPI 对 envelope 和错误结果提供一致 schema。

`Motte.AspNetCore` 提供 `MotteApiEnvelope<T>`、`MotteResult<T>.ToApiResult(...)`、`MotteApiResponseWriter` 和 `MotteExceptionHandler`。`MotteHttpException` 可明确指定安全的 4xx/5xx 错误映射；验证失败和可识别的坏请求映射为 400/相应客户端状态，未知异常记录完整服务端日志但仅返回通用 500 和 trace ID。错误 writer 会清除已有响应并添加 `Cache-Control: no-store`。业务结果默认失败映射为 400，可显式指定 4xx/5xx；Host 需注册 `MotteAspNetCoreModule` 并调用 `UseMotteExceptionHandler()`。

### 6.4 OpenAPI 与 Scalar

`Motte.AspNetCore.Scalar` 基于 ASP.NET Core 原生 `Microsoft.AspNetCore.OpenApi` 生成器和 `Scalar.AspNetCore` UI，不引入 Swashbuckle 或 Swagger UI。Host 调用 `AddMotteOpenApi()` 注册共享文档，并在映射完各模块 endpoint 后调用 `MapMotteOpenApi()` 暴露 JSON 文档和 Scalar 页面；默认文档名为 `v1`，默认路径为 `/openapi/{documentName}.json` 和 `/scalar`。该实现聚合同一 Host endpoint datasource 中所有已映射模块的 endpoints。Host 可按环境有条件映射文档端点，生产默认不应无意开放 API schema。

动态 API 自动生成 tag、统一 envelope 的 200/400/500 response metadata；有授权要求的 endpoint 另标注 401/403。`[MotteRateLimit]` 会补充 429 metadata，`[MotteIdempotent]` 会补充 409/413/503 metadata。业务契约可用 `[MotteApiOperation("Users", "Create a user", Description = "...")]` 定义稳定 tag、summary 和详细说明；没有显式 tag 时按应用服务接口名推导。输入 DTO schema 由 Minimal API 的 `[FromBody]` 参数推导。模块可通过 `AddMotteOpenApiDocumentTransformer<TTransformer>()` 向共享文档贡献安全方案、公共说明、版本信息等文档转换逻辑；认证模块应负责注册与其实际认证方案一致的 security scheme，不能只在 Scalar UI 中预填 token。分页等业务响应需由 operation metadata/模块 transformer 显式补充，不能从通用 envelope 自动猜测。

```csharp
builder.Services.AddMotteOpenApi();
builder.Services.AddMotteOpenApiDocumentTransformer<OrdersOpenApiTransformer>();

var app = builder.Build();
app.MapOrdersApplicationEndpoints();
app.MapInventoryApplicationEndpoints();
if (app.Environment.IsDevelopment())
{
    app.MapMotteOpenApi(title: "Acme API");
}
```

多版本或不同受众需要多个文档时，使用不同 document name 和 `OpenApiOptions.ShouldInclude`/endpoint group metadata 进行有意过滤；未分组的 endpoint 默认会包含在每个文档中。Scalar Agent 默认关闭，避免本地交互 UI 意外调用外部 Agent；Scalar 可通过 `configureScalar` 配置布局、主题和认证交互；文档里的认证 scheme 仍需由 OpenAPI transformer 提供。不得添加 Swashbuckle/Swagger UI 作为旁路。

### 6.5 参数与响应加解密

`Motte.AspNetCore.Crypto` 是本框架自有、可选的应用层载荷保护模块；它不是 TLS 的替代品，也不默认加密所有路由。Host 在应用服务方法上添加 `[MottePayloadProtection]`，并调用 `AddMottePayloadProtection()`、注册密钥提供器和重放存储，再按 §6.2 的次序调用 `UseMottePayloadProtection()`。

- 先定义威胁模型：只有当 TLS 终止点/中间代理不在完整信任边界内，或业务协议明确要求端到端载荷保护时，才启用应用层加密；生产环境仍强制 HTTPS。
- v1 范围限定为 `application/json` request body 与统一 response envelope。Route、query string、普通 header、HTTP status 和协议元数据仍可见；敏感值不得放入 URL。文件流/多段上传与 SignalR payload 不自动进入此机制。
- 使用 AES-GCM（12-byte nonce、16-byte tag）和版本 1 JSON envelope：`version`、`keyId`、32 个十六进制字符形式的 `requestId`（GUID `N` 格式）、Unix 秒 `issuedAt`、Base64 `nonce` / `ciphertext` / `tag`。请求 AAD 为 UTF-8 的换行分隔字段：`motte-payload`、版本、`request`、大写 HTTP method、原始 escaped path-and-query、key ID、request ID、issuedAt、`0`；响应使用 `response` 和实际 HTTP status。客户端必须使用与服务端完全一致的 path-and-query 字符串。
- Host 提供 `IMottePayloadKeyProvider`，返回 16/24/32-byte AES key；框架不内置密钥、密钥交换、KMS 或客户端 SDK。未知 key 拒绝请求；提供器/存储遇到暂时故障应抛出 `MottePayloadProtectionUnavailableException`，中间件 fail-closed 并返回 503。生产环境必须通过受保护配置注入密钥并设计轮换/短期重叠。
- AEAD 防篡改不等于防重放。默认容许时钟偏差为两分钟；请求按 `keyId:requestId` 在成功解密后，通过 Host 提供的 `IMottePayloadReplayStore` 原子登记至接受窗口结束。多实例部署必须使用共享、原子且具 TTL 的存储；没有可靠实现不得启用该功能。
- 密文载荷默认上限 1 MiB（可配置至 16 MiB）；请求 envelope 的 wire size 另受限。解密失败/过期/重放返回未加密 400，超限返回 413，provider 故障返回 503；认证/授权短路响应保持未加密。标记 endpoint 的成功和业务错误 JSON envelope 均加密；204/205/304 不带响应体，401/403 响应保持原样。
- 中间件会清理临时请求明文、响应明文缓冲和复制的密钥；不得记录请求/响应内容、密钥或 token。该机制没有内置密钥协商，也不隐藏路由、query、header 或 status，客户端需以受控协议实现配套互操作。

### 6.6 Localization

`Motte.Localization` 定义命名资源、文化信息、资源查找和 fallback 规则，资源首选随模块程序集内嵌的 JSON 文件；业务模块各自维护资源，公共错误码/验证消息通过共享资源提供。`Motte.AspNetCore` 接入 ASP.NET Core request-localization 管线：

- 仅允许配置中声明的 culture；根据明确配置的来源（如 `Accept-Language`，可选 cookie）选择文化，无法匹配时按 tenant 默认文化、应用默认文化依次回退。
- 验证错误和全局异常响应保留稳定的 machine-readable error code，并按当前请求文化生成展示消息；不要让客户端依赖本地化文案判断业务状态。
- 领域实体和数据库中保存稳定代码/原始值，不持久化当前语言的展示文本。后台作业、队列消费者不继承请求的 ambient culture；需发送本地化通知时显式传入目标文化。

### 6.7 请求限流与幂等

`Motte.AspNetCore` 基于 ASP.NET Core 限流能力提供可声明的 endpoint policy，不自行实现计数算法：

- 匿名请求可按来源地址和 endpoint 做粗粒度保护；认证后按用户/租户/endpoint 应用配额。租户维度只能使用已解析并验证的 `ICurrentTenant`，不能信任客户端任意提交的 tenant key。
- 通过 `AddMotteRateLimiting(...)` 注册 ASP.NET Core 原生策略，或用 `AddMotteFixedWindowRateLimitPolicy(...)` 快速注册 fixed-window；应用服务方法使用 `[MotteRateLimit("policy-name")]` 生成 endpoint policy metadata，并在 routing 后调用 `UseMotteRateLimiter()`。拒绝响应使用标准 envelope、HTTP 429 和 limiter 提供的 `Retry-After`。登录、refresh token、短信验证码和高成本查询应使用互相独立的策略。
- 仅使用经验证的身份/tenant context 或受信任的来源地址构造 partition key；不要直接采用客户端 tenant header。避免无界高基数 key。ASP.NET Core 默认 limiter 是单进程协调，不等于集群全局配额；多实例全局限制仍需显式选择共享协调实现并定义故障策略。
- `[MotteIdempotent]` 仅为选定写 endpoint 启用 `Idempotency-Key`。Host 必须调用 `AddMotteIdempotency()`，并注册 `IMotteIdempotencyStore` 与 `IMotteIdempotencyPartitionResolver`；缺失 key 返回 400、处理中或同 key 不同请求返回 409、store 故障 fail-closed 返回 503。partition resolver 必须使用已认证主体/已验证 tenant 等受信任 scope；store 要原子比较 SHA-256 请求摘要并获取 key。摘要绑定 method、Host、escaped path/query、Content-Type、Accept/Accept-Encoding/Accept-Language/Content-Encoding 与有界请求 body；默认请求/响应 body 上限各 1 MiB，配置上限各 64 MiB。响应快照重放 status、body、Content-Type 及有限的安全 header；不支持 `Set-Cookie` 响应。
- 工作单元在有 pre-commit 回调时会**再保存一遍参与者**（回调本身可能产生新写，审计器就靠这一趟落盘），所以**一次性**的参与者必须自己幂等：`CompletionParticipant` 记住已经写过，第二趟直接跳过。否则第二次 `UPDATE … WHERE Status = InProgress` 影响 0 行被判成租约失效，一笔本来正确的业务写被回滚，而幂等键还被占着。规则写在 `MotteQuickSqlUnitOfWork.CommitAsync` 的注释里，用例是 `PreCommitWorkDoesNotReplayTheCompletionParticipant`。
- store 的完成记录必须与业务写入处于同一个数据库事务，避免“业务已写但未记录幂等键”。不提供内存成功回退，也不能把自定义 store 宣称为跨消息代理的 exactly-once 保证。**两个时长已经分开**：`InProgressLease`（默认 5 分钟）只管一次声明能占多久，`RetentionPeriod`（默认 24 小时）管已完成响应可重放多久。此前两者共用保留期，崩溃或失败的请求会把自己的 key 锁一整天，而 409 又让客户端几十秒后回来重试，自相矛盾。endpoint 抛异常时 middleware 调 `ReleaseAsync` 主动交还 key（按 lease 条件删除，只有持有者能删，输掉竞争的重复请求不会误删赢家的记录）；响应超限与提交失败同样释放。
- 持久化契约位于 `Motte.Idempotency`，provider 位于 `Motte.Idempotency.QuickSql`。当请求中注册了 `Motte.Uow` 适配器时，idempotency middleware 在成功获取 key 后打开外层工作单元：endpoint 通过 `IMotteUnitOfWorkManager.Current` 登记业务 context，store 的 `CompleteAsync` 登记完成记录，middleware 统一提交。**没有落成结果的那些情况一律回滚并交还 key**：端点抛出、响应超限、存储写失败、提交失败，以及端点最终返回 5xx——异常处理中间件在幂等中间件之内，所以一个坏掉的端点到这里已经变成 5xx envelope 而不是异常，把它当成功存下来等于同时犯两个错：提交了回滚本该抹掉的写，并把一次故障钉成 24 小时内可重放的答复。交还放在边界结算**之后**（先提交或回滚、再删），因为获取本来就是脱离 ambient 事务自提交的，删除若还在那条将回滚的事务里做，key 会白占一个租约。没有 UoW 适配器时仍使用存储自身的事务语义，但不承诺与业务写入同事务。获取 key 使用主键插入或带 lease 条件的更新，不做长时间持有事务。`ReleaseAsync` 只删 in-progress 且 lease 匹配的行，所以释放一个已经完成或已被别人接手的 key 是无操作。**边界选项由 `MotteUnitOfWorkRejection.ResolveBoundary` 统一算**：读端点 metadata、再落 `Motte:HttpApi` 约定，两个 owner（filter 与 middleware）共用同一份，否则幂等端点声明的 `Transaction`/`Isolation` 会被静默丢弃。

## 7. 自定义 JWT 认证与权限授权

### 7.1 Auth 模块职责

- 使用 QuickSql 管理用户、凭证摘要、启停状态、角色关联、refresh token 记录和撤销记录。
- 通过 ASP.NET Core JWT Bearer 组件验证 token；框架负责用户认证数据和签发流程，不自制加密算法。
- Access token 使用短有效期；refresh token 采用高熵随机值，服务端仅保存摘要，单次轮换并检测重放；登出/封禁时可撤销 refresh token。轮换是**跨进程原子**的：`MotteRefreshToken` 带 `ConcurrencyStamp`，QuickSql 按成员名约定把它编进 `WHERE`，两个并发兑现只有一个保存得下来，输的一方收到 `Identity.RefreshTokenReused` 且不会留下第二个后继令牌（`SaveChanges` 自带事务，冲突即整体回滚，插入的候选后继一并作废）。这一路**不吊销整条链**——重复提交不是偷窃的证据，把赢家刚建立的会话一起杀掉只会把可用性问题当成安全问题；真正的重放（兑现已轮换完的旧值）仍由 `ReplacedByHash` 分支判窃并撤销整链。
- 签名密钥从受保护配置/密钥管理系统加载，支持 `kid` 和密钥轮换；启动时校验 issuer、audience、签名算法、密钥长度与时钟偏差配置。
- Token 仅放最小稳定声明（subject、tenant、必要的 security stamp/version）；权限变更与租户成员变更应有失效/版本策略，避免发出无限膨胀的权限 claim。
- 密码哈希使用成熟的标准库实现和可升级参数；不自行设计散列方案。

当前用户上下文的归属与数据来源分开定义：

- `Motte.Security` 提供 `ICurrentUser` 与 `MotteSecurityModule`，以匿名身份作为安全默认值；契约暴露稳定 `Id`、`UserName`、认证状态及角色/声明查询，不负责查询用户数据库。
- `MotteAspNetCoreModule` 将当前用户实现替换为 scoped `HttpContextCurrentUser`，只读取当前 `ClaimsPrincipal` 中通过认证的 identities；未认证 identity 上的 claims 及任意 request header 不会成为可信用户 ID。JWT Bearer 验证成功后 principal 才可信。
- 用户档案（显示名、邮箱、状态等）和用户/角色的权威记录归 `Motte.Identity`；确需最新档案时通过 Identity/Application 查询，不把所有档案字段塞入 JWT 或每次解析 `ICurrentUser` 时隐式查库。
- `ICurrentTenant` 独立归 `Motte.MultiTenancy`；tenant claim 可作为租户选择/一致性校验输入，但最终租户仍由已验证的租户解析流程确定。
- 后台 job/消息没有 `HttpContext`：`Motte.Security` 的 `MotteExecutionPrincipal` / `IMotteExecutionContext` 承载显式主体，`Motte.Authorization` 的 `IMotteExecutionScope` 让 job/consumer/seed 在同一执行流中声明主体与租户，并在退出时恢复原值。未声明主体时当前用户为匿名并 fail closed，不会沿用上一个请求或入队者的 ambient user；指定租户时会通过 `ITenantStore` 验证租户存在且启用。HTTP 请求优先使用已认证 identity，无已认证 identity 时回退到显式执行主体，任何请求头都不能声明主体。

当前实现中，账号数据由 `Motte.Identity` 的 QuickSql 表承载：`MotteUser` / `MotteRole` / `MotteUserRole` / `MottePermissionGrant` / `MotteRefreshToken`，主键由 QuickId 雪花分配（`IMotteIdGenerator` 契约在 `Motte.Core`，workerId 来自 `MotteQuickSqlOptions.WorkerId`，未显式配置时按机器名+进程号派生并在启动日志写一次——共享的常量默认值是唯一一种"只在两台节点都已经在写之后才暴露"的重复主键成因）。唯一性不用可空的 `TenantId` 列表达，而是由框架维护的非空 `OwnerKey`（`t:{tenantId}` 或 `host`）与归一化名字组成复合唯一索引，避免各数据库对 NULL 唯一语义不一致。`MottePasswordHasher` 使用 PBKDF2-SHA256，散列串内嵌版本与迭代次数，因此上调工作因子只影响下一次改密并可回报 `SuccessNeedsRehash`；失败计数达阈值写 `LockoutEnd`，禁用账号或改密都会轮换 `SecurityStamp`。凭据校验对"用户不存在"与"密码错误"返回同一码，锁定与禁用另有可区分的码。**两条配套规则**：账号不存在时也要对 `IMottePasswordHasher.DummyHash` 走一次同等工作量的散列，否则"查无此人"毫秒级返回、存在则要跑完整 PBKDF2，端点就成了一台账号枚举机；失败计数走跟踪写入并在 `DbUpdateConcurrencyException` 上按 `DatabaseValues` 里的现值重算后有限重试（≤2 次）——之所以不用 set-based 自增，是因为审计变更记录的是实体写入，绕过跟踪就把"某人连续猜密码"这条安全事实从审计表里删掉了，而并发丢失由并发令牌裁决。`ChangePasswordAsync` 与登录同闸（锁定、禁用、失败计数、成功后归零），见上文改密段。

**改密不是校验密码的旁路**：`ChangePasswordAsync` 与登录走同一套闸——先判 `IsLockedOut`（`Identity.LockedOut`）与 `IsEnabled`（`Identity.Disabled`），当前密码错时同样 `RecordFailedAccessAsync` 计一次失败，成功后把 `AccessFailedCount` 归零并清 `LockoutEnd`。此前它只验当前密码，于是任何知道用户 id 的人都能拿这个端点无限在线爆破，而且被锁/被禁账号照样改密。**注意这条口径的代价**：角色成员关系与授权判定依赖登录时写入 access token 的角色声明（见 §8），所以"从库里移掉角色"最迟在 access token 寿命到期才对所有会话生效；要更短就把 `AccessTokenLifetime` 调小，别指望服务端撤销能穿透一枚已签发的 JWT。

`Motte.Authentication.Jwt` 侧：`MotteJwtOptions.Validate()` 在启动时要求 issuer/audience、恰好一枚可签发密钥、HMAC 密钥不少于 32 字节、access token 不超过 1 小时、clock skew 不超过 5 分钟；`kid` 取自密钥标识，`ValidAlgorithms` 锁死 HS256（拒 `alg=none` 与算法替换），处于有效期窗口内的全部密钥参与验签以支持轮换重叠。Bearer 参数经 `AddOptions<JwtBearerOptions>(scheme).Configure<IMotteAccessTokenIssuer>` 注册，避免与宿主的 options 注册顺序竞争；`MapInboundClaims = false` 保持签发声明原样。登录/刷新/登出端点由生成器产出 `MapMotteAuthenticationJwtApplicationEndpoints()`，认证拒绝走显式 401/403/423 状态而不是伪装成 200 的 envelope。refresh token 只存 SHA-256 摘要并记录 `FamilyId`：兑现即写 `ReplacedByHash`，再出现已替换的行即判定重放并撤销整条链；账号 stamp 变化、禁用或删除同样终止该链。安全方案由 `MotteJwtOpenApiSecurityScheme` 贡献给文档，与实际校验方案一致。

外部 OIDC/社交登录可作为后续认证 provider 扩展，不要求本次 v1 依赖 Identity 或实现完整 OAuth Authorization Server。

### 7.2 Permission 模块

模块注册稳定权限定义（名称、描述、父级、默认值）；用户、角色、租户的授权判定通过统一授权服务。`Motte.Authorization.Abstractions` 定义策略/requirements 和资源授权契约；`Motte.Authorization` 实现 permission policy provider/handlers，并注册到标准 ASP.NET Core Authorization。动态 endpoint 把 policy name 作为 metadata，由 policy provider/handler 查询缓存/存储并执行身份、权限与租户成员关系检查；不额外拆 `Motte.AspNetCore.Authorization`。

endpoint policy 适合在进入应用服务前验证通用权限；需要判断用户是否能访问某个具体订单/文件等资源时，应用服务必须先加载资源，再调用资源授权服务执行 resource-based authorization。不能仅凭 endpoint 上的 policy metadata 推断资源所有权已验证。

当前实现中，模块通过 `IPermissionDefinitionProvider` 贡献权限目录，`PermissionDefinitionManager` 冻结目录并对重复名称报错；role/user value provider 批量查询 `IPermissionGrantStore`，显式拒绝覆盖任何授权——**并且与 provider 顺序无关**：检查器先分别收集 grant 与 denial 再相减。原先按 provider 顺序即时加减，等于把“拒绝绝对”交给注册顺序决定；约定扫描按类型名排序后，宿主自己加的 provider 很容易排在 user provider 之后，把一条单用户拒绝悄悄改回授予。未注册 grant store 时默认拒绝。`AddMottePermissionPolicies()` 包装已有 policy provider，把裸权限名解析为 policy 并注册 scoped handler；显式注册的同名 policy 优先。

有效权限集按主体与租户缓存，键形如 `authz:grants:e{state}:t{tenant}:u{subject}`：`state` 是**两颗计数器的折叠值**——`authz:epoch:t{tenant}` 里的每租户一代，加上 `authz:gen:u{subject}` 里的每主体一代，都用 `HINCRBY` 原子推进（计数器与 JSON 信封值在 Redis 上不是同一种表示，走 `IncrementAsync` 再按信封读会在共享 provider 上直接读失败）。失效的顺序是**先推进代数、再按模式删除**：一个在撤销之前就开始计算的权限集，写回时落在已经作废的命名空间里，读者看不见它——这一点必须靠代际而不是靠“删除”来实现，因为删除挡不住迟到的写回。检查器每轮读一次 `state`，把同一个值同时用于读和写，所以“写完被淘汰”是确定行为而不是时序运气。**为什么需要第二颗计数器**：只按租户计代时，`InvalidateUserAsync` 能推进的只是调用方环境租户的那一代，而它要退役的主体条目分布在所有租户里——从宿主作用域或跨租户会话里撤销一个主体，租户 7 的代纹丝不动，那次在撤销之前就开始的求值就会把旧答案写回读者仍在用的键上，一路活到缓存到期。主体自己的代才是它的每一条键（不论落在哪个租户）都会读的计数器；代价是每次鉴权首次求值多读一颗哈希字段，且换主体不再顺带作废整租户（这正是想要的收窄）。租户级失效仍只推进 `authz:epoch:t{tenant}`：它一次改变该租户所有主体的 `state`。`InvalidateAllAsync` 走整片清理（代数一并归零），其残留窗口是同一次清理进行中的迟到写回，这是有意接受的边界而不是遗漏。

需要如实分开两件事：**角色成员关系是通过 access token 里的角色声明进入判定的**（`MotteAuthApplicationService` 在登录与刷新时用 `GetRoleNamesAsync` 取库，写成 claim），所以移除成员后最迟的失效窗口是 access token 寿命，而不是权限缓存寿命；`RemoveFromRoleAsync` / `AddToRoleAsync` / `DeleteAsync(role)` / `SetEnabledAsync(false)` 仍会调用失效器（`IMottePermissionCacheInvalidator`），因为缓存与令牌是两道独立的过期闸，缺一道就是另一种陈旧。宿主没接缓存实现时，`MotteAuthorizationAbstractionsModule` 在 post 阶段 `TryAdd` 一个 `NoopPermissionCacheInvalidator`，Identity 的写路径因此不强依赖授权实现程序集。

`IMotteResourceAuthorizationService` 按资源类型运行显式 evaluator，任一拒绝即拒绝，否则回退到 permission 判定；`MotteForbiddenException` 由 `Motte.AspNetCore` 映射为统一 403 envelope。

缓存必须有权限变更失效机制；多租户权限查询以当前租户为边界。认证主体无效与已登录但无权限分别返回 401/403。管理员绕过不能由普通业务 claim 或请求参数触发，必须是显式授权代码路径并留下审计事件。

## 8. 多租户与混合隔离

### 8.1 租户解析和上下文

建议租户选择优先级：

1. 由受信任域名/子域映射租户（公共 API 首选）。
2. 必须允许显式选择时，读取请求头/路由中的候选 Tenant Key；完成认证后校验该主体可访问该租户。
3. JWT 中的 tenant claim 表示令牌的目标租户，必须与请求最终租户一致或按明确的多租户策略重新授权。

租户上下文是 request/job scope 中的不可变值，记录解析来源与验证结果。请求体里的 `TenantId` 不是可信数据；普通应用服务不接受它覆盖当前租户。Host 管理操作和跨租户任务通过单独、显式、可审计的系统执行上下文完成。

当前实现中，`Motte.MultiTenancy.Abstractions` 提供 `ICurrentTenant`（AsyncLocal、同步 `Change` 作用域、默认 host）、`TenantInfo` / `TenantStorageMode`、`ITenantStore`、`ITenantResolveContributor` 与记录来源和校验结果的 `ITenantResolutionContext`；`MotteMultiTenancyOptions` 持有租户注册和 `DomainMappings`，`AllowClientTenantSelection` 默认关闭。`MotteTenantResolver` 先按注册顺序跑 contributor（受信域名 → header/query），再叠加令牌的 tenant claim：claim 可以填补请求未选择的租户，任何与 claim 不一致的候选（包括显式 host 结局）都判为拒绝；header/query 候选必须有已认证主体并通过 `ITenantMemberValidator`。`Motte.AspNetCore` 的 `UseMotteTenantResolution()` 在认证之后应用租户，被拒绝的请求直接返回 403 `Tenants.NotPermitted`，不会退回 host 作用域而扩大可见范围；启用客户端选租户但没有注册真实成员校验器会在启动期失败，`Motte.Identity` 的 `MotteTenantMemberValidator` 以账号归属回答该问题，并在校验时临时进入候选租户的 scope 以便独立库正确路由。

### 8.2 数据库策略

租户注册信息包含存储模式：

- **SharedDatabase**：多个租户共享数据库/表，租户实体含 `TenantId`；查询和写操作必须受当前租户约束。
- **DatabasePerTenant**：租户映射到独立数据库连接；连接串工厂基于已验证租户上下文解析，连接串来自安全配置/密钥系统，不能由请求传入。
- 路由策略对同一租户保持稳定，数据库迁移按 tenant storage mode 执行；禁止在普通请求中任意切换到另一个 tenant database。

QuickSql 的 `AddQuickSqlOrm` 支持 scoped ORM、按 scope 解析连接串的 factory，以及 ORM 创建后的 `AfterBuild` 装配；这与每请求 tenant context 匹配。共享库模式可在每个 scoped ORM 上注册 `mandatory: true` TenantId 全局过滤器；每租户独立库仍保留租户上下文校验，避免错误路由带来跨租户访问。

**关键限制**：QuickSql 文档明确指出，普通链式查询/更新/删除上的全局过滤器与 `SaveChanges`、批量写路径的语义不完全相同。因此不能仅凭一个全局过滤器就声称所有写路径都具备租户隔离。框架的 UoW/仓储层需：

- 禁止应用直接通过未受控的 `QuickSqlOrm` 写租户数据，或提供经过审查的模块级写接口。
- 对 `SaveChanges` / bulk / 原生 SQL 等旁路建立明确策略，保证写入实体 TenantId 与当前租户一致，并约束更新目标范围。
- 对跨租户系统工作提供单独的受控 API，不复用普通租户仓储的忽略过滤器能力。
- 建立针对所有实体写出口的 tenant isolation 测试；无法保证的 QuickSql 操作应在框架表面拒绝或明确要求开发者显式处理。

已落地的接线：`AddMotteQuickSqlOrm` 在每个 scoped ORM 的 `AfterBuild` 中以接口键 `ITenantEntity` 注册 `mandatory: true` 过滤器（`IgnoreQueryFilters()` 压不住），并按 ambient tenant 解析连接串；`DatabasePerTenant` 租户缺连接串时抛错，绝不回落到共享库。由于全局过滤器不管 `SaveChanges` 与批量，`MotteDbContext` 在调用基类保存前统一走 change tracker，完成租户归属赋值、审计列落写（并显式标脏，否则不会进 `SET`）与跨租户写拒绝（`MotteTenantIsolationException`）；链式写侧由 `AuditValue` 逐列承担同一规则。测试覆盖读、链式更新/删除、跟踪 insert/update、`UpdateRange` 批量、host 与租户作用域、以及每租户独立库路由。

跨租户的系统工作（开通、迁移、host 管理）走 `Motte.QuickSql` 的 `IMotteCrossTenantScope`，两个入口语义不同、不要混用：

- `RunAsync(purpose, …)` 是**唯一**挂起隔离的入口。必须给出用途字符串，进入时写一条 warning 级审计日志，工作运行在一个专用 DI scope 上——该 scope 的 ORM 在构建时既没挂租户过滤器也没有写闸，所以语句仍要自己点名目标租户；重复进入当场拒绝，退出后普通 scope 的过滤照旧。
- `RunForTenantAsync(purpose, tenant, …)` 是**按单租户**的受控入口：它先从登记的 `ITenantStore` 水合租户记录（因此 `DatabasePerTenant` 能正确路由，未登记租户当场 fail-closed），但**保留**强制租户过滤器与写闸——名字里的"for one tenant"就是它的能力边界。此前这个重载直接转调 `RunAsync`，于是共享库上"为某租户跑一段活"实际拿到的是主机库上无过滤无守卫的 ORM；这个语义已修正并有用例钉住（租户内作业只能看见该租户的行）。

测试覆盖跨租户读、写闸挂起、嵌套拒绝、未知租户 fail-closed、以及租户 scope 的隔离保持。

仍未闭合的是原生 SQL 本身：它不继承任何过滤器，已有测试把这条边界固定下来（未带租户谓词的 `UPDATE` 会跨租户生效）。框架口径因此是——触碰租户表的手写语句必须自带 `TenantId` 参数化谓词，跨租户需求一律改走上面的受控 scope，而不是复用普通租户仓储。

### 8.3 跨数据库边界

一个 QuickSql 事务只覆盖同一数据库/集群；不假定多个 tenant database 之间存在 XA/两阶段提交。跨租户或跨数据库业务使用明确的编排/Saga 和可重入步骤。Outbox 存储在产生业务数据的同一数据库，以便本地事务原子提交。

## 9. 工作单元、事务和事件

### 9.1 UoW 生命周期

`Motte.Uow` 持有 provider-neutral 的工作单元契约和生命周期协调；`Motte.QuickSql` 在同一 QuickSql 集成模块中提供 scoped ORM/session、ChangeTracker 与事务适配，以及仓储、过滤和种子数据接线。QuickSql 实现依赖 UoW 契约，但 UoW 抽象本身不依赖 QuickSql。

HTTP 命令、后台 job 和消息消费分别建立独立 UoW scope：

1. 建立 DI scope，解析当前用户/租户/trace context。
2. 解析本数据库目标的 scoped `QuickSqlOrm` 及实际参与的模块 typed contexts；每个 context 有自己的 ChangeTracker，并登记租户 filter、审计 AOP 和 soft-delete 行为。
3. Query endpoint 默认不为了统一而强开写事务；command 的事务由显式 UoW policy 控制，避免无意义地延长连接占用。
4. 写场景中由 UoW 在执行流同步帧中建立事务；QuickSql 的 `BeginSessionTransaction()` 是跨异步帧共享事务的候选接口，必须针对 middleware/application service 的实际异步帧模型编写集成测试。
5. 收集并校验所有参与 contexts 的待保存实体/事件，按依赖顺序保存；异常时回滚并保留原始异常。
6. 成功提交后释放 scope、事务和 ChangeTracker。

QuickSql `SaveChanges` 已自带事务策略，显式 UoW 与 ORM 内部事务的关系必须在实现阶段验证，避免重复嵌套事务或产生“半批提交”。不能依赖环境事务在所有 async 调用边界中自动传播；QuickSql 文档明确了 `AsyncLocal` 的父帧限制及 session-pinned 事务的用途。

当前实现中，`Motte.Uow` 只提供 provider-neutral 契约；`Motte.QuickSql` 的 scoped manager 用 `BeginSessionTransaction()` 把事务钉在本 scope 的 ORM 上，`SaveChanges` 因此自动加入同一事务而不自行提交。应用服务显式 `Enlist` 所有参与模块 typed context，UoW 按登记顺序保存、统一提交；提交失败时回滚并清空各 context 的 ChangeTracker，未提交即释放则按回滚处理，原始异常优先于清理异常。一个 scope 生命周期内只允许一个 UoW：环境事务槽位属于调用方执行帧，异步帧内的清理无法回写该槽位，第二个事务必须新建 scope。非事务 UoW 仍提供统一保存入口，但各存储自行提交，回滚只能丢弃内存中的挂起状态。

### 9.2 领域事件与集成事件

- **本地领域事件**：由聚合产生，作用域限于当前进程和当前业务事务。默认在提交前由应用事件调度器处理，使同一 UoW 内的本地写入能一并提交；处理器不能做不可逆外部副作用。
- **提交后回调**：用于提交成功后触发进程内通知/缓存失效等非原子操作；失败需记录、可重试或以失效重建保证一致性。
- **集成事件**：代表模块/系统边界消息。在业务事务中写入同库 Outbox；Outbox dispatcher 在 commit 后投递到本地传输或 RabbitMQ，成功收到 publisher confirm 后标记完成。
- Consumer 使用 Inbox/幂等键，在业务变更与消费记录可同库事务时一起提交；ack 在提交成功后发出。

SQL 提交与 RabbitMQ 发布之间无法作单一原子提交。设计目标是 **at-least-once + 幂等去重 + 最终可恢复**，不是 exactly-once。每个事件包含稳定 message ID、类型/版本、tenant、correlation/causation 信息和发生时间，不在消息中携带访问令牌或不必要的个人数据。

### 9.3 生成的应用服务端点默认进工作单元（已实现）

源生成器给每个生成的端点挂 `MotteUnitOfWorkEndpointFilter`，并写入 `MotteApplicationServiceMetadata`（服务接口 + 方法名，供审计把动作行归到方法而不是 URL）。规则：端点始终有一个工作单元；写操作默认事务化，`GET/HEAD/OPTIONS` 不事务化——查询没有可回滚的东西，为它开事务只会把连接占到请求结束。方法返回后才提交，这样提交失败会表现为错误 envelope，而不是描述了一份从未落库数据的成功响应。作用域里已有边界时（幂等 middleware 先开）只加入不重复开，谁开谁结算。

`[MotteUnitOfWork]` 可写在方法上，也可写在服务接口上覆盖整张契约（方法上的声明优先，生成器按此顺序取值）。三个关键取值是枚举而不是可空类型：C# 不允许特性参数使用可空值类型（`bool?` 会直接 CS0655），可空写法等于交付一个没人设得了的开关；`MotteUnitOfWorkTransaction`（`Inherited`/`Enabled`/`Disabled`）表达“这条端点是否事务化”，`MotteUnitOfWorkIsolation`（`Default` + 五个级别）表达“用哪个隔离级别”，`IsDisabled` 彻底退出边界，`CommitOnRejection` 见下。生成器遇到无法输出的参数类型报 `MOTTEAPI006`（错误级）而不是抛异常：源生成器抛异常只会得到一条 CS8785，端点静默不生成。

**拒绝提交的例外**：事务化端点抛异常会回滚方法写过的一切。这对半成品订单是对的，对“被拒绝的登录”是错的——失败计数与由它导致的锁定是安全事实，回滚等于让攻击者每次失败后清空战场。`CommitOnRejection = true` 时，`MotteHttpException`（<500）与授权拒绝会提交已记录的证据再抛出；服务端故障仍回滚，因为那不是应用选择的结局。判定规则收敛到 `MotteUnitOfWorkRejection`，由过滤器与幂等 middleware 共用：边界可能被任何一方先开，规则不一致就会让同一份证据取决于谁在结算。

**隔离级别默认 `Unspecified`**（`MotteUnitOfWorkOptions`、`MotteHttpApiOptions` 同此）。命名级别是要求而非提示，驱动不支持时直接拒绝开启事务：Microsoft.Data.Sqlite 在 QuickSql 走 immediate 路径时拒绝显式 `ReadCommitted`，先前每 SQLite 部署一个事务化端点就 500。默认让存储自己决定，宿主在确知数据库支持时再按端点或 `Motte:HttpApi:IsolationLevel` 指定。

## 10. 本地队列、RabbitMQ 与 QuickJob

### 10.1 业务消息队列

| 属性 | Local provider | RabbitMQ provider |
|---|---|---|
| 目标用途 | 开发、单进程或明确允许丢失的内部异步任务 | 生产持久化消息、跨进程消费 |
| 队列容量 | 有界；容量满时 backpressure 或按明确策略拒绝 | broker 管理 durable queue / persistent message |
| 重启恢复 | 不保证；进程重启丢失未完成消息 | 结合持久化队列、消息和 publisher confirms 恢复 |
| 交付语义 | 进程内尽力处理 | at-least-once；consumer 必须幂等 |
| 重试 | 有界延迟重试，耗尽后显式失败记录/死信队列语义 | 有界重试、延迟策略、DLQ、人工 replay |

统一 `IMessageBus` / producer/handler 契约，Local 与 RabbitMQ provider 使用相同的消息 envelope。Local 用有界 `Channel<T>` 或等价机制，不默认无限增长；当队列满时显式等待、拒绝或返回容量错误，不静默丢弃。对于 RabbitMQ，确认/拒绝顺序、重连、shutdown drain、死信与 retry topology 都是适配器职责。

持久化要求通过 Outbox 保证“业务提交后消息最终可投递”。若应用直接调用 RabbitMQ producer 而绕过 Outbox，则必须显式接受数据库提交与消息投递之间的不一致窗口。

### 10.2 定时及后台作业

QuickJob 管理 cron/interval/once/on-demand 调度、并发门与重试策略。框架需提供 Host 生命周期托管和 scope-aware executor，使每次 handler 执行都获取新的 DI scope 和可选 UoW。

QuickJob 当前默认 `InMemoryJobStore`，它不提供进程重启后的状态恢复。其 `IJobStore` 是独立扩展点；需要持久化/多实例协调时设计 `QuickSql` adapter，按 QuickJob store/lease 契约实现原子 claim、lease 过期和执行历史。RabbitMQ 不能自动替代此 store；job 处理时发送集成消息仍走消息队列模块。

## 11. 审计、设置、对象存储和缓存

### 11.1 审计

审计记录至少区分请求审计、应用操作审计与实体变更审计，包含时间、actor、tenant、trace/correlation ID、模块/操作、实体标识、结果和脱敏后的变化摘要。审计记录需可配置保留期、可分页查询，必要时异步写入。

审计日志是有明确留存/查询需求的业务或安全事实；普通诊断日志用于定位运行问题，二者不可互相替代。QuickSql AOP 可用于记录 SQL 观测、耗时、失败和慢查询，但 SQL 日志不是完整业务审计：应在应用操作/UoW 边界记录业务语义。密码、Authorization header、连接串、令牌、密钥和敏感列必须脱敏/排除。审计失败策略要按数据合规要求明确；安全关键操作不可无日志静默成功。

#### 11.1.1 已定稿的审计形状（2026-12-03，参考 ABP 审计系统）

一个 HTTP 请求对应一条审计记录，四层结构照搬 ABP 的 `AuditLogInfo → AuditLogActionInfo → EntityChangeInfo → EntityPropertyChangeInfo`，落到 `Motte.AuditLogging` 的三张表：

- `MotteAuditLog`（根）：application、actor id/name、tenant id、action、result、execution time/duration、correlation ID、client IP、User-Agent、HTTP method/URL/status，以及**请求参数摘要、响应内容、错误明细**三段 JSON。
- `MotteAuditLogAction`：service/method/参数 JSON/耗时，一个请求可多条（ABP 同名概念）。
- `MotteAuditLogChange`：change type（inserted/updated/deleted）、实体类型全名、实体键、属性名、**原值与新值都存**（对齐 ABP 的 `OriginalValue`/`NewValue`），值均经过脱敏。

字段忽略与脱敏按 ABP 的三档机制对齐，命名统一加 `Motte` 前缀：

- `[DisableMotteAuditing]` 可标注在应用服务类型、方法、**参数**和实体属性上；标注参数时保留参数名、把值替换为 `null`（ABP 就是这个语义），而不是整条不记。**生成端点上的读取范围要写清**：中间件只看端点 metadata，而端点是从契约生成的——所以生效的是标在**契约接口**或接口方法上的声明，源生成器会把它们转成 `.WithMetadata(new DisableMotteAuditingAttribute())`；实现类生成器根本看不见，标在那里不算数（这颗特性因此必须允许 `Interface` 目标，用例 `DisableAuditingCoversEveryPlaceAnOperationIsDeclared` 钉住它）。
- `MotteAuditLoggingOptions.IgnoredEntityTypeNames` / `IgnoredParameterNames` / `IgnoredPropertyNames` / `IgnoredUrlPrefixes` 做类型、名字、URL 前缀级排除；`EntityHistorySelectors` 决定哪些实体参与变更审计。
- 值一律走 `IMotteAuditValueRedactor`：命中敏感名（password/token/secret/stamp/authorization/connectionstring/apikey/salt/hash 等子串）替换为 `***`；超长按 `MaxValueLength` 截断并附 SHA-256 短摘要（不同长值仍可区分，但不落原文）；二进制只存长度+摘要。

与 ABP 有意不同的三点，写清楚免得被当成抄漏：

1. **响应内容默认不记**。ABP 不存响应体；这里按需求支持记录，但只在 `CaptureResponses = true`、路径不在排除清单、Content-Type 为 JSON、长度截断的前提下写（选项全名见 §11.1.2）。`/api/auth/**` 与登录/刷新/登出端点始终排除，否则 refresh token 会进审计库。
2. **审计写入失败默认抛出**（ABP 的 `HideErrors` 默认 `true` 会吞）。安全关键操作不能无记录静默成功；要吞就显式设 `HideFailures = true` 并由实现自己写诊断日志。
3. 审计行**与业务写同一个事务**提交（ABP 用独立 UoW 保存审计）。因此回滚时审计也不留，不会记录一个没真正发生的变更；需要记录"被拒绝/失败"的操作时显式 `SubmitAsync(denied|failure, ...)`。
4. **实体变更默认全采集**（ABP 默认一条都不记，必须显式 `AddAllEntities()`）。前提是我们有强制脱敏器与长度上限，不会把凭证原文写进审计表；真要省空间就用 `IgnoredEntityTypeNames` / `EntityHistorySelectors` 收窄，而不是默认关闭。

落库入口就是 `MotteAuditLogWriter`：它同时实现 `IMotteAuditLogWriter` 与 `IMotteEntityChangeSink`，并把自己登记为 UoW 参与者，所以"换一种落库方式"= 换这个 scoped 注册，不再单开 `IMotteAuditStore`（多一层接口只把 ORM 依赖挪个地方，测试面反而变大）。**`IMotteAuditLogContributor`（已实现，对齐 ABP 的 `AuditLogContributor`）**：约定扫描登记的集合契约（Scoped），根行落库前依次调用，上下文给 `Services`、可变的 `Record`、以及已采集的 `MotteAuditRequestInfo`。存在的理由是模块才知道的事实——业务主键、作业名、外部关联号——这些今天只能塞进新加的 `MotteAuditLogRecord.ExtraProperties`（2048 的 JSON 列，一列而不是每模块一列，理由就是加列需要迁移）。两条硬规矩：**每个贡献者各自包 try/catch**（审计痕迹因为一次补写抛错而消失，比缺这份补写更糟——错误记日志，行照写）；**贡献者填的是空位，不是别人的决定**——根行 `Action` 的最终优先级是「应用 `SetAction` 显式命名 > 贡献者命名 > 路由派生 > `unspecified`」，这段优先级在 `MotteAuditLogWriter` 里一次做完（用例分别钉住前三档）。

HTTP 侧的知识**不进贡献者**：`MotteApplicationServiceMetadata` 换成动作名发生在中间件里（它手上就有 `HttpContext` 与端点元数据），用的是新增的 `IMotteAuditLogWriter.SetActionIfUnset`。第一版把它做成 `EndpointAuditLogContributor` 并靠 `IHttpContextAccessor` 反查，测试立刻暴露两个问题：只调用 `UseMotteAuditLogging()` 而没组 `MotteAspNetCoreModule` 的宿主根本没有注册 accessor（贡献者静默失效），而且让一个抽象扩展点依赖比它更低层的知识——中间件知道的东西不该绕一圈从容器里捞回来。

请求侧采集（URL/method/status/耗时/参数/响应体）由 **`Motte.AspNetCore`** 的中间件 `UseMotteAuditLogging()` 负责，放在 `UseMotteTenantResolution()` 之后，这样 actor 与 tenant 已可信。**有意偏离原稿**：中间件不放在 `Motte.AuditLogging` 里，因为那会让一个数据模块带上 `Microsoft.AspNetCore.App` 框架引用，作业/消息宿主仅仅引用审计模块就被迫依赖 ASP.NET 共享框架。审计模块保持 provider 中立，Web 侧装配由 `Motte.AspNetCore` 负责，方向与 §2"可选能力由宿主决定"一致。

一个请求一行、且行与数据同事务，靠"延迟根行"实现：中间件先 `BeginRequest()` 占住 entry id，UoW 参与者提交时把根行与变更行一起写进同一事务；请求结束时 `CompleteRequestAsync()` 用 `UPDATE` 补上只有跑完才知道的字段（status、耗时、响应体、失败摘要），并追加错误行。因此：回滚后不留变更行（根行也随之消失），只写过数据的 GET 也会被记下来（`HasWrittenRows` 时必补全），而异常逃出管线时状态按 500 记（除非已有处理器写过 4xx/5xx）。响应体默认不采集，采集时先按 JSON 解析再走同一脱敏器，非 JSON 或超过上限的响应只计数不落原文。

correlation id 由 `Motte.Security` 的 `IMotteCorrelationIdProvider` 统一供给：存在 `Activity.Current` 时复用 W3C trace id，否则生成一个 GUID 并沿异步流程流动（同一次操作里日志、审计、事件用的是同一个值）；`UseMotteAuditLogging()` 会采纳请求头 `X-Correlation-Id` 覆盖它，审计根行按 `CorrelationId` 建索引。这样审计表不依赖诊断日志是否开启，也能与 trace 对齐。

#### 11.1.2 审计配置面（实现照此命名，不再另起一套）

`MotteAuditLoggingOptions` 是唯一配置入口，分组如下（全部已实现）：

| 分组 | 选项（默认值） | 含义 |
| --- | --- | --- |
| 总开关 | `IsEnabled` = `true` | 关掉后完全不采集、不写库 |
| | `ApplicationName` = 入口程序集名 | 多应用共库时区分来源 |
| | `IsEnabledForAnonymousUsers` = `true` | 只留已认证主体时置 false |
| 采集范围 | `IsEnabledForSafeRequests` = `false` | GET/HEAD/QUERY 默认不记（对齐 ABP `IsEnabledForGetRequests`） |
| | `AlwaysRecordOnFailure` = `true` | 异常或被拒时仍记录，即绕过"安全方法不记"这条过滤；`IgnoredUrlPrefixes` 与端点上的 `[DisableMotteAuditing]` 仍然优先（它们表达"这个端点不许记"） |
| | `IgnoredUrlPrefixes` | 按 URL 前缀整条排除（ABP `IgnoredUrls`） |
| | `IgnoredEntityTypeNames` / `EntityHistorySelectors` | 哪些实体参与变更审计；选择器一旦存在就单独决定 |
| 请求参数 | `CaptureRequestParameters` = `true` | 记 action/service/method/参数 JSON；`[DisableMotteAuditing]` 标注的参数**保留名、值置 null** |
| | `MaxValueLength` = `256` | 单个值超长按 §11.1.1 规则截断并附 SHA-256 短摘要 |
| | `SensitiveParameterNames`（与属性名共用脱敏器） | 额外敏感名，子串、大小写不敏感 |
| 响应内容 | `CaptureResponses` = **`false`** | 默认不记响应体 |
| | `MaxResponseLength` = `4096` | 超出截断+摘要 |
| | `ResponseContentTypes` = `["application/json"]` | **精确列表**：只有列出的媒体类型才落响应体，`application/vnd.acme+json` 这类厂商类型要显式加进来（`+json` 后缀不再自动放行，否则任何新类型都会绕过这条闸门）；二进制/流不入库 |
| | `IgnoredResponsePathPrefixes` = `["/api/auth"]` | 登录/刷新/登出永久排除，防止 refresh token 落审计库 |
| 错误明细 | `IncludeExceptionType` = `true` | 异常类型名 |
| | `IncludeExceptionMessage` = `true` | 消息文本（经脱敏与 `MaxExceptionMessageLength` 截断） |
| | `IncludeExceptionStackTrace` = **`false`** | 栈默认不入库：栈里可能带路径、参数值与内部类型名 |
| | `IncludeExceptionData` = `false` | 异常 `Data` 字典，开启前必须逐键过脱敏 |
| 失败策略 | `HideFailures` = **`false`** | 审计写失败默认抛出（ABP `HideErrors` 默认 `true`，这里相反，理由见 §11.1.1 第 2 条） |
| 归属 | `MachineName` | 记录来源机器 |

记录形状随之固定为四类行（一张根表 + 三张子表），非 HTTP 入口（作业、消息消费）也走同一形状，只是没有请求/响应两段：

- 根 `MotteAuditLog`：application、actor、tenant、action、result、时间/耗时、correlation、client IP、User-Agent、HTTP method/URL/status、错误摘要。
- `MotteAuditLogAction`：service、method、参数 JSON、耗时——**请求参数落在这里**，一个请求多条。
- `MotteAuditLogChange`：实体类型全名、实体键、change type、属性名、原值、新值——值全部过脱敏器。
- `MotteAuditLogError`：序号、异常类型、消息、栈（按开关）、来源 action——**错误明细落在这里**，一个请求多条。

响应体作为根表的一个列（`ResponseBody` + `ResponseCaptured` 标记），不再单开表：一个请求只有一份响应。

URL 的查询串在写库前逐值过脱敏器（`?refreshToken=…` 变 `?refreshToken=***`，非敏感值原样保留，敏感名按 `IsSensitive` 判定）：URL 是纯文本列，不走 JSON 遍历，不做这一步就等于把 token 原文存进审计库。响应体解析失败（客户端中途断开、NDJSON）时退化为按文本截断存储，不让审计写入因解析异常抛出。

### 11.2 Setting

设置声明类型、默认值、可修改范围和敏感级别。推荐解析覆盖次序：

```text
系统默认 → 系统配置 → 租户设置 → 用户设置
```

用户级覆盖只能覆盖允许用户自定义的 key；敏感设置不通过普通设置 API 回显。写入按调用方所处的层级落行（`SetAsync` 写主机行或租户行，`SetForUserAsync` 才写主体行）：否则已登录管理员要设租户级默认值时，会改成自己的那一行。缓存（可选 QuickRedis）需有一致的失效键和版本策略；数据库仍是持久化来源。

`Motte.Settings` 表示运行期可变的业务设置，不替代 Host 部署配置或 secret management。启动期选项通过 .NET configuration/options 绑定并校验；密码、签名密钥、连接串和 provider 凭证只从受保护的环境/密钥系统读取，不写入普通租户/用户设置，也不通过管理 API 回显。

已实现形状（2026-12-04）：

- `MotteSettingDefinition` 声明 `Name` / `Group` / `ValueType` / `DefaultValue` / `Scope` / `IsSensitive` / `AllowedValues` / `MaxLength`；**未声明的名字是错误**（`MotteSettingNotFoundException`），不给自由键写入口，拼错在调用点就炸。
- `IMotteSettingDefinitionProvider` 标了 `[MotteCollectionContract(Singleton)]`，由 §3.4 的约定扫描收集，宿主不手写；`MotteSettingDefinitionManager` 在构造期跑完所有 provider，**重名直接抛**，`MotteSettingsModule.OnApplicationInitializationAsync` 主动解析它，把声明冲突放到启动而不是第一次读。
- `MotteSettingScope { Host, Tenant, User }` 是**能改到多深**的上限，不是写入目标：行落在调用方当前所处的层级，比上限深的一律 `MotteSettingScopeException`（租户改 Host-only 设置被拒），而宿主仍能给 User 级设置写全局默认值——否则新装环境没有起始值。
- 解析链 `用户行 → 租户行 → 主机行 → 部署配置（`Motte:Settings:<name>`）→ 声明默认值`；只存覆盖，删行就回到上一层，不存"默认的副本"。
- 存储用单列非空 `OwnerKey`（`host` / `t:{tenantId}` / `u:{userId}` / `t:{tenantId}:u:{userId}`）+ `(OwnerKey, Name)` 唯一索引：可空两列的唯一索引允许两条主机行（NULL 与 NULL 不相等），正是要避免的"两台节点不一致"；`u:{userId}` 这一档是给单租户部署的，没有租户也要能存主体偏好，否则宿主上下文里的用户级设置直接不可用。大小写折叠在**声明期**兜底：`MotteSettingDefinitionContext.Add` 按不区分大小写查重，因为 MySQL/OceanBase 默认排序规则会把只差大小写的名字折成同一行，留到运行时才显形就是一行设置莫名失效。
- `IMotteCache` 在设置里是**可选**注入（与权限缓存不同）：没有 provider 时每次读走库，代价是一次查询而不是正确性；写入按 `setting:t{tenant}:u{user}:` 前缀失效。`MotteSettingsOptions.CacheDuration` 默认 30 秒，设 0 关闭——设置通常是为了"现在就生效"而改的。
- 安全边界：`GetAllAsync()` 默认剔除 `IsSensitive` 项，要拿敏感值必须显式 `includeSensitive: true`，管理 API 不得把这个参数透传给客户端。曾经声明过的 `IsVisibleToClients` 已删除：框架没有面向客户端的设置面，一个没人读的开关只是让人以为它挡了什么。能不能把某个值发给浏览器是**授权决定**，属于将来真正暴露设置的那个端点；今天挡敏感值的是 `IsSensitive`（列表默认剔除，取值需显式 `includeSensitive`）。**注意**：写敏感设置的端点必须标 `[DisableMotteAuditing]`，否则审计的请求体/响应里会带着原文（脱敏器按属性名判断，`{"name":"Mail.Password","value":"..."}` 里的键是 `value`，认不出来）。

### 11.3 对象存储

统一 `IBlobStore`/`IObjectStorage` 合约，并通过 provider 能力声明区分上传、下载、删除、分段上传、签名 URL 等能力。MinIO 和阿里云 OSS 都是明确支持的目标，不假设它们由同一个 SDK 或完全相同的签名语义实现。

- **MinIO provider**：作为独立 provider，通过 endpoint、region、凭证、TLS 和 MinIO SDK/API 配置接入；集成测试覆盖 path-style/virtual-host-style、分段上传、ETag/checksum 和预签名 URL，不因兼容协议标签而假设所有行为一致。
- **阿里云 OSS provider**：独立对接 OSS 原生 SDK/API；处理 region/endpoint、bucket、服务端凭证/角色授权、STS 临时凭证和 OSS 签名 URL。MinIO 与 OSS 不共享未经验证的签名或能力假设。
- **Local provider**：开发/测试时使用；限制根目录、规范化 object key 并防止路径穿越。
- 数据库保存对象元数据（tenant、bucket/provider、object key、长度、content type、hash、创建者、时间），文件字节由 provider 保存。
- 写入、删除、读取前验证当前用户与租户对该 object 的授权；不能因知道 object key 就获得访问权。
- **所有远端 bucket/container 默认私有**，不配置 public-read；存储凭证放在受保护的 secret/role 配置中，不能写入源代码、公开配置样例或日志。
- 大对象采用流式读写、取消令牌和大小限制；不将整个文件无界缓存在内存。
- 需要直传/下载时只签发短 TTL 的预签名 URL/临时授权；签名前已完成对象授权检查，不把桶改为公开桶。若 provider 无安全签名能力，使用框架授权代理下载。
- 文件扫描、内容类型校验、加密和保留期作为可插拔策略，不宣称对象 key 本身是安全机制。

### 11.4 短信通知

短信属于外部通知能力，不与 RabbitMQ 消息队列或 QuickJob 调度器混为一层。`Motte.Sms` 定义 `ISmsSender` 等 provider-neutral 契约，`Motte.Sms.Aliyun` 负责阿里云适配；通知应用服务将“发送短信”建模为明确命令。

- 提供模板标识、经验证的模板参数、目标号码、业务用途和幂等/关联 ID；模板内容、签名、地区和发送频率由配置/供应商规则管理。
- provider 凭证仅从受保护配置或云端角色凭证加载。号码、验证码、模板参数和 provider 原始错误在日志/审计中脱敏；验证码不能明文长期存储或重复回显。
- 登录验证码、交易通知、营销短信需区分用途、有效期、退订/同意和速率限制策略；不能把验证码重试当作普通消息无限重发。
- 通过 Outbox 在业务事务提交后调度发送，失败按有界退避重试；provider 超时可能造成“已发送但响应丢失”，因此尽可能传递幂等键，并将可能重复发送作为明确语义处理。
- 保存发送状态/供应商消息 ID 和异步回执；回调需验证来源签名、抗重放并按 tenant/业务关联安全归档。供应商侧限流、余额不足、模板审核失败等错误映射为可观测的 provider 状态。
- 阿里云是当前选定的 provider；SDK 版本、凭证来源、区域配置、模板/签名管理和回执 endpoint 在实现阶段定稿。其他供应商仍可新增独立 provider，不改变 `Motte.Sms` 契约。

### 11.5 SignalR 实时通信

`Motte.AspNetCore.SignalR` 面向已连接客户端推送实时状态、通知和进度；它不是可靠消息队列或事件持久化层。

- Hub 的连接身份使用统一认证/授权管线；建立连接和加入 user/tenant group 时重新验证授权，group key 由服务端从可信的 `ICurrentUser` / `ICurrentTenant` 生成，不接受客户端任意指定其他用户或租户的 group。
- 业务变更后的实时推送优先由已提交的领域/集成事件触发，避免在数据库事务提交前向客户端广播未最终成立的状态。
- 消息只携带客户端需要的最小 DTO；重要业务通知仍保存到数据库或经 EventBus/Outbox 可靠投递，断线客户端可通过普通 API 补拉。
- 多实例部署通过明确选定并验证兼容性的 SignalR backplane/托管服务扩展；QuickRedis 不因已有 Redis 客户端就自动视为 SignalR backplane。测试断线重连、组隔离、背压与实例扩展。
- 连接/用户 presence 是短暂运行态，不作为用户在线的强一致事实或业务审计记录；限制连接数、消息大小、发送频率并对认证 token 做日志脱敏。

### 11.6 缓存与 Redis

`Motte.Caching` 只提供 provider-neutral 缓存契约，**框架不带任何默认实现，也不引用任何 Redis 客户端**；`Motte.Caching.QuickRedis` 是默认集成方案，把契约适配到 QuickRedis，并且是唯一引用客户端库的程序集——以后换别的 Redis 客户端只动这一颗，业务代码不改。选择哪个 provider 由**运行项目**决定：框架模块（含 `Motte.AspNetCore`）不注册 provider，宿主在组合根显式接入。

契约面（够用即可，不镜像全部 Redis 命令；实现名统一带 `Async`，见 `IMotteCache`）：string 读写 + TTL + 区分未命中与缓存的 null + `GetOrAddAsync`、键管理（`KeyExistsAsync` / `RemoveAsync` / `ExpireAsync` / `TtlAsync` / `IncrementAsync`）、Hash 全套（`HashSetAsync` 单字段与批量 / `HashGetAsync` / `HashGetAllAsync` / `HashDeleteAsync` / `HashExistsAsync` / `HashIncrementAsync`）、Set 全套（`SetAddAsync` / `SetMembersAsync` / `SetRemoveAsync` / `SetContainsAsync`）、ZSet（`SortedSetAddAsync` / `SortedSetRangeAsync` 按 rank 且支持负下标 / `SortedSetScoreAsync`），以及 glob 模式删除（`RemoveByPrefixAsync` / `RemoveByPatternAsync`，`*` 匹配任意段）。`TtlAsync` 的三态按 Redis 语义映射：键不存在 → null，无过期时间 → `TimeSpan.Zero`。**不做 list / stream / pub-sub**：那是消息与失效广播的职责，混进缓存契约会把两件事搅在一起。

- 框架不再提供进程内 provider：多实例不一致是隐性正确性问题，静默退化比启动失败更难查。需要单进程/测试场景时由调用方自备替身（测试册的 `MotteTestCache` 走 §3.4 的约定注册，用 `MotteCacheSingleFlight` 保持并发合并语义与 provider 一致，不算产品实现）。宿主没接 provider 而图里有东西要 `IMotteCache` 时，解析在启动期就抛，`MotteCachingTests` 钉住这条行为。

失效与键设计：键必须带命名空间段（如 `authz:grants:t{tenantId}:u{subject}`），使"按主体 / 按租户 / 全量"三类失效都只等于一次前缀或 glob 删除；provider 只在配置的 `KeyPrefix` 命名空间内匹配与删除，`ClearAsync` 不执行 FLUSHDB；容量与淘汰交给服务端 `maxmemory` 策略，Redis 5.0 无字段级 TTL，所以只使用键级 TTL。冷键并发合并是进程内的（两个节点同时未命中会各跑一次工厂），跨节点去重不在缓存契约里承诺。

- 缓存项具有明确 key、TTL、大小/容量限制和序列化契约；写入数据后按业务规则失效或版本化相关缓存。可增加防击穿/并发合并，但不得无限缓存用户/租户高基数字段。
- 数据库仍是权威来源；缓存不可用时是回源、拒绝还是降级由具体用例明确，不能静默返回伪造默认值。
- 缓存 provider 不隐式承担 SignalR backplane 语义；多实例实时推送需单独选择并验证 backplane，不因使用 QuickRedis 就默认认为其兼容。

### 11.7 数据保留（已实现）

只有三类数据会无上限生长：幂等记录、refresh token、审计日志。`IMotteRetentionParticipant` 由约定扫描登记，`MotteRetentionRunner` 一轮把每个参与者按 `BatchSize` 分批删到 `MaxBatchesPerRun` 上限；`MotteRetentionService`（`BackgroundService`）按 `Motte:Retention` 的节律跑，`Enabled = false` 时宿主可从自己的调度器调用 runner。

**跨实例互斥**：`MotteRetentionRunner` 开跑前先取 `Motte:Retention` 的 `IMotteRetentionGate` 租约（表 `MotteRetentionLease`，一行一个作业名），拿不到就跳过本轮并记 Debug。取租约是一条 `UPDATE ... WHERE Name = @name AND ExpiresAt <= @now`，不是先读后写——先读后写正是两个实例都自认为赢了的窗口；行级串行让败者的谓词重算后匹配 0 行。行不存在时才 INSERT，唯一键冲突说明别人刚建了活租约，本轮同样跳过。结束早释放（写回 `now` 并把 Owner 写进谓词，被顶替的死租约释放不掉活租约），进程被杀则靠窗口自然到期。租约时长用 `Interval`：一轮跑得比节律还久时可能被第二个实例加入，删除谓词本身幂等，重叠只是浪费，不是错误。宿主已有单跑保证（自己的调度器）时替换 `IMotteRetentionGate` 即可。

一轮覆盖所有可达数据库：先共享库，再每个自带数据库的租户；每个目标新建作用域并在解析服务之前切换租户（连接在构建时挑选），删除在跨租户会话里进行——过期行属于所有租户，也属于任何一个都不合适，挂起过滤与写守卫并按 §8.3 的规则记一条警告。批次短于 `BatchSize` 即表示该表已删尽；被别的节点抢先删过会让批次“变短”，剩下的由下一轮取。

三条不变量，都由用例固定：

- 幂等记录只删 `Status = Completed` 的。进行中的行 `ExpiresAt` 是租约截止点，一个跑过租约的长请求不是过期数据，删掉它等于允许并发重复执行，而原请求再也存不下响应。
- refresh token 在“失效 + 宽限期”之后才删，默认 14 天：被替换的旧令牌是重放即偷链的证据，证据要活过客户端真离线两周再回来的诚实场景。
- 审计日志默认永不删除，`AuditLogRetention` 由人设定；一旦设定也只删本 `Application` 的行——多应用共用一张表是既有设计，谁都没权删邻居的审计史。删除按“子表先、根表后”放在同一事务里，中断的批次不会留下指向已消失根行的子记录。

三个删除谓词各自的索引（`MotteIdempotency.ExpiresAt`、`MotteRefreshToken.ExpiresAt`、`MotteAuditLog(Application, ExecutionTime)`）已写进实体：跨租户扫描用不上 `(TenantId, ExecutionTime)` 的前导列，没索引就是全表扫 + 排序，一轮最多 100 批。每种数据单独可关：`IdempotencyGracePeriod`、`RefreshTokenGracePeriod`、`AuditLogRetention` 都是可空时长，`null` 表示这一类永久保留、其余照旧清理——一个运维眼里的垃圾，另一个眼里的证据，不该用一个总开关绑架三张表。默认口径（明确取舍）：清理**默认开启**，因为这三张表只会涨不会落；但真正的破坏性一档仍由人触发——审计日志没有 `AuditLogRetention` 就一条都不删。表还不存在（还没跑迁移）时参与者失败被记为错误、其余参与者照跑，下一轮再来；有了租约，这种刷屏从每副本一次变成整簇一次。

## 12. 性能、可观测性与 .NET 11

### 12.1 性能原则

- API route、模块目录和静态注册优先由 source generator 生成，避免每请求反射、表达式编译和 `Reflection.Emit`。约定扫描只在组合期执行一次，运行期不再反射；扫描根与命中结果在启动诊断里可见。
- 消费端优先 async API、`CancellationToken` 和 `ValueTask` 的合适场景；不为所有方法盲目改用 `ValueTask`，避免 API 复杂度大于收益。
- 所有队列、并发 worker、批次和缓存均有可配置且有上限的容量；默认值应通过压测选定。
- 利用 QuickSql/Redis 内置连接池和共享 schema metadata；按请求 scoped 的 ORM/DbContext 不可跨线程并发共享。
- 优化 JSON/DTO、日志和审计热路径时先做 allocation/吞吐基准，再保留优化；避免把业务数据复制进过度通用的动态字典。
- 对高基数 tenant/user/route 标签做指标保护；不将敏感标识当作无界 metric labels。

### 12.2 源生成器与 AOT 边界

**当前状态（2026-12-06 决定）：AOT/裁剪是预留 profile，不是 v1 要求，也不是支持承诺。**运行时只有 JIT 基线这一条受支持路径；约定扫描（§3.4）是唯一的注册方式，源生成清单没有实现，也**不允许**在 README、包描述、XML 文档或发布说明里被写成已具备的能力。预留的意义在于已经定好接口形状与验收条件，启用时不必重新设计：清单由 `Motte.Generators` 按程序集产出、宿主编译期聚合、与扫描路径用同一批用例对拍、QuickSql 走唯一聚合 lookup（§5.4）。

下面各条是**启用后**才生效的约束，保留在此作为预留口径：

建议生成器承担应用服务 endpoint、权限定义、模块静态清单和需要时的序列化 metadata，并在编译期给出诊断。运行时代码使用生成的强类型委托/注册表，不要求动态代码生成。

QuickSql 已有实体源生成器与 AOT-safe 注册入口，但其文档给出的 G1-only 模式有适用限制（例如 Fluent 配置、动态驱动发现、部分投影/导航功能并不全在同一 AOT profile）。因此：

- 普通 .NET 11 JIT 部署为第一支持基线。
- AOT/trimming 一旦启用即按 provider/模块逐个声明，每个都需通过 linker analyzer、发布和真实执行冒烟测试。**约定扫描注册属于 JIT 基线 profile**：裁剪会剥掉只被反射引用的类型，因此 AOT 下必须改用源生成清单注册的同一批服务，不能把扫描路径宣称为 AOT 支持。
- 生成器自身可因 Roslyn 宿主限制采用独立目标框架；不能把 analyzer 的 TFM 与应用运行时 TFM 混为一谈。
- `runtime-async=on` 是框架默认编译特性；其他运行时/预览 feature flags 不自动启用，需先完成兼容性验证、相关测试，并在性能相关场景证明收益。

### 12.3 可观测性

日志使用 `Microsoft.Extensions.Logging` 的结构化 API；Host 负责选择日志 backend/sink。`Motte.AspNetCore.Serilog` 是可选集成，用于 Serilog Host 配置与 HTTP request logging，不是必需依赖。通过 `ILogger`、`ActivitySource`、`Meter` 和标准健康检查暴露请求/模块/数据库/队列/job 的诊断接口。

- 使用结构化字段和稳定事件模板；热路径优先 `LoggerMessage` source generation，避免字符串插值、无界对象序列化和高基数字段。
- 在日志 scope 中关联 trace/correlation ID、模块/操作、tenant 及受限的 actor ID；不得默认记录 request/response body、密码、token、密钥、连接串、完整个人数据或原始 SQL 参数。脱敏在写入 provider 前执行。
- 日志后端/传输失败不得伪装成持久成功；异步日志队列须有界，并暴露丢弃/积压指标。业务审计按 11.1 的持久化和失败策略执行，不能依赖普通日志 provider 作为唯一记录。
- 定义 RabbitMQ 队列深度、重试/DLQ 数、Outbox 积压、job 延迟、QuickSql 慢查询和租户路由失败等指标。

健康探针区分 liveness 与 readiness：liveness 只反映进程是否还能工作；readiness 反映启动是否完成及当前工作负载必需依赖是否可用。可选 provider 不应无条件阻断 readiness；健康响应不暴露连接串、内部异常或敏感配置，也不在每次探针请求中执行昂贵查询。迁移与初始化由部署/DbMigrator 流程负责，不由探针触发。

## 13. 概念性使用方式

Program.cs 保持 ABP 风格的薄启动入口：创建 Host、指定唯一根模块、构建和运行。业务模块与 provider 组合放在 `OrdersHttpApiHostModule`，不在启动文件里铺开一串 `AddXxx` 配置。模块注册、Options 配置、生成 endpoint mapping、OpenAPI 聚合与 Scalar 文档已实现；离线可运行的 quick-start 见 `src/Motte.Sample`（模块开发指南仍待补）。

```csharp
using Motte.Modularity;
using Motte.Options;
using Motte.AspNetCore;
using Motte.AspNetCore.HttpApi;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddMotteApplication<OrdersHttpApiHostModule>();
builder.Services.AddMotteOptions<MinioOptions>(builder.Configuration)
    .Validate(options => Uri.TryCreate(options.Endpoint, UriKind.Absolute, out _),
        "Minio endpoint must be an absolute URI.");
builder.Services.AddAuthorization();
builder.Services.AddMottePermissionPolicies();

var app = builder.Build();
app.UseMotteExceptionHandler();
app.UseRouting();
app.UseAuthentication();
app.UseMotteTenantResolution();
app.UseAuthorization();
app.UseMotteExceptionHandler();
app.MapAcmeShopOrdersHttpApiApplicationEndpoints();
await app.RunAsync();
```

`AddMotteApplication` 注册的 hosted service 会在 Host 启动时初始化模块，并在关闭时逆序清理；标准 Options 启动校验在 hosted service 启动前执行。`AddMotteOptions<TOptions>(configuration)` 默认使用类型名去掉末尾 `Options` 作为 section（如 `MinioOptions` → `Minio`），也可传入显式 section name。`MotteError` / `MotteResult<T>` 提供与 HTTP envelope 无关的应用错误结果；HTTP 层可用 `ToApiResult` 转换。`OrdersHttpApiHostModule` 作为组合根依赖业务模块、`MotteAspNetCoreModule` 及所选 provider。动态 API 生成器需由 consumer 的 analyzer/package 引入；服务实现由业务模块注册，认证/授权 middleware 由 Host 配置（顺序见 §6.2：`UseAuthentication` → `UseMotteTenantResolution` → `UseAuthorization`）。JWT 认证模块已注册 Bearer 方案与文档 security scheme，权限名到 policy 的映射由 Host 调 `AddMottePermissionPolicies()` 显式启用。宿主配置仍来自标准 .NET configuration 和环境变量，不把业务装配逻辑塞回 Program.cs。

应用服务概念示例：

```csharp
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Motte.AspNetCore.HttpApi;

public interface IBlobAppService : IApplicationService
{
    [Authorize(BlobPermissions.Files.Default)]
    [MotteRoute("GET", "/api/blobs/{id}")]
    ValueTask<BlobDto> GetAsync([FromRoute] long id, CancellationToken cancellationToken);
}
```

`Authorize` 是 `Microsoft.AspNetCore.Authorization.AuthorizeAttribute`；它应标注在方法上（该 attribute 不允许标注接口），policy name 由 `Motte.Authorization` 的 policy provider/requirements 解析并保留到生成 endpoint。该 policy 做通用权限预检；若需验证具体 Blob 的所有权/租户归属，应用服务加载 Blob 后还必须调用 `Motte.Authorization.Abstractions` 的资源授权契约。生成 endpoint 的 DTO route/query/body/service 参数均需显式绑定 metadata；用户代码通过 `ICurrentTenant` / `ICurrentUser` 获取执行上下文，不直接依赖 HTTP request context。

## 14. 分阶段实现与验证建议

除 Phase 1、HTTP 基础行为、首版动态 API endpoint 生成与请求验证、递归 DataAnnotations 验证和 Mapperly 映射生成集成已落地部分外，以下列出后续实现顺序。`Motte.Core` 提供 `[DependsOn]`、模块依赖图校验、按依赖顺序执行服务配置阶段、`AddMotteApplication<T>()` 注册入口、Host 托管的异步初始化/逆序关闭、`AddMotteOptions<TOptions>()` 启动校验，以及 `MotteError` / `MotteResult<T>`。`Motte.Validation` 提供 DataAnnotations 和自定义验证器执行服务。`Motte.ObjectMapping` 提供显式强类型映射契约和 DI 注册，`Motte.ObjectMapping.Mapperly` 提供 Mapperly 源生成器集成。`Motte.AspNetCore` 提供统一 envelope、应用结果映射、全局异常处理和首版动态 API 源生成。实现与测试位于 `src/` 和 `tests/Motte.Core.Tests`。模块依赖图用显式 `[DependsOn]` 声明（不靠扫描猜模块）；模块之外的服务注册由 `MotteConventionScanner` 在组合期扫描引用闭包完成（规则见 §3.4），JIT 路径已实现；AOT 的等价源生成清单属预留项，不在当前路线（§12.2）。

按功能跟踪的可勾选实现进度见 [todo.md](./todo.md)；本节保留目标阶段和架构验证建议。

### Phase 1 — Core 与模块骨架

- 建立 .NET 11 host、模块依赖图、选项校验、生命周期和错误/结果契约。
- 测试启动顺序、依赖环/缺失模块诊断、shutdown 和 scope 释放。

### Phase 2 — HTTP API、对象映射/验证、载荷加密、Scalar 与统一行为

- 实现应用服务 generator、路由/绑定/授权 metadata、对象映射与验证管线、可选载荷加解密、全局异常与 envelope、OpenAPI 聚合和 Scalar。
- 测试重复路由、无效签名诊断、映射字段白名单、验证分层、加密协议互操作/篡改/重放/密钥轮换、限流与 429、幂等键并发重放/内容冲突、序列化、HTTP status 和错误脱敏。

### Phase 3 — Security、Identity/Authentication、Authorization 与 MultiTenancy

- 实现用户/角色/权限 schema、自定义 JWT/refresh token、安全策略、租户解析和混合存储路由。
- 进行跨租户读取/写入、SaveChanges/bulk/raw SQL 边界、权限缓存失效、token rotation/replay 的负向测试。

### Phase 4 — QuickSql UoW、领域事件、审计和设置

- 构建 scoped ORM/模块 DbContext 注册、独立 DbMigrator、按模块聚合 schema、版本化 SQL migration、种子初始化、UoW 事务策略、审计和设置覆盖规则；测试提交/回滚、迁移重跑/失败恢复、种子幂等、事件顺序、审计脱敏和多 DB 限制。
- 验证 QuickSql `BeginSessionTransaction` 与实际调用链、实体跟踪和事务嵌套行为。

### Phase 5 — 消息、后台作业、实时通信、通知与存储 provider

- 实现 bounded local queue、RabbitMQ、Outbox/Inbox、QuickJob Host/执行 scope、QuickSql `IJobStore` adapter、SignalR、短信 provider、MinIO、阿里云 OSS 和 local storage。
- 做 broker/数据库重启恢复、publisher confirm 后重放、重复消费幂等、DLQ replay、job lease 过期及 provider 故障测试、SignalR 认证/租户 group 隔离、短信回执/重试、大文件流式与私有访问测试。

### Phase 6 — 性能、兼容性与发布

- 为核心请求、生成 API、QuickSql UoW、事件/队列和对象存储建立可重复基准与性能预算。
- 评估普通 JIT 的 .NET 11 支持；逐模块验证 trimming/AOT profile，不把未覆盖的 profile 宣称为支持。
- 输出 quick-start sample、模块开发文档、配置参考、升级/迁移说明和可观测性指南。

### 质量门槛

- 每项功能提交前完成代码自审、格式检查、构建和相关测试；审查发现的问题修复并复查后才可提交。
- 新增公开 API/扩展点及复杂生命周期、安全或性能逻辑时提供准确注释；避免无意义或过时注释。
- 所有异步入口传递取消令牌；后台停止时有有界 drain/shutdown 时间。
- liveness/readiness 探针分别验证进程存活和必需依赖就绪，不泄露敏感诊断信息。
- 用户和租户隔离测试覆盖读、更新、删除、跟踪保存、批量和原生 SQL 等每种暴露写路径。
- 持久消息消费者测试覆盖 crash window 与至少一次投递；不以仅运行一次的单测证明恢复能力。
- 性能要求用明确工作负载、硬件/运行时和 P50/P95/P99、吞吐、分配量记录；没有可比基准时只报告事实，不写相对性能宣传。

## 15. 需要在实施阶段再定的事项

以下不阻塞本架构提案，但开始代码实现前必须结合目标用户和实际驱动定稿：

- 框架最终命名、项目/包拆分数量与版本策略。
- 具体默认数据库 provider、DbMigrator 的版本表/脚本发布格式及租户数据库自动建库边界。
- RabbitMQ 客户端库、重试拓扑、DLQ 运维/replay 权限和消息 schema 演进规则。
- 用户登录方式、密码策略、MFA/外部 OIDC 是否纳入 v1。
- MinIO 与阿里云 OSS provider 的 SDK/STS/临时授权策略、兼容性测试矩阵，以及对象加密/KMS/病毒扫描和多区域策略。
- 阿里云短信 SDK 版本、模板/签名审批流程、国家/地区策略与发送配额。
- 对象映射生成器支持的映射语法范围、是否提供可选第三方验证器适配器。
- 默认响应 envelope 的错误码目录、分页/批量 API 约定，以及首个公开 API 采用的版本来源和弃用策略。
- 性能目标的数字门槛与压测硬件。Native AOT **已定**：v1 不承诺，仅预留（§12.2）。
