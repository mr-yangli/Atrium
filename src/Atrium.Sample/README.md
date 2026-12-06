# Atrium quick-start 示例

最小可运行的 Atrium Web 宿主：**不需要数据库、Redis 或 JWT 密钥**，`dotnet run` 就能起来。目的是展示组合方式，不是展示全部模块。

## 运行

```bash
dotnet run --project src/Atrium.Sample/Atrium.Sample.csproj
# 想换端口：ASPNETCORE_URLS=http://127.0.0.1:5080 dotnet run --project src/Atrium.Sample/Atrium.Sample.csproj
```

然后试几个端点：

| 端点 | 看什么 |
| --- | --- |
| `GET /ping` | `AtriumResult<T>.Success(...)` + `ToApiResult` 产出的统一成功 envelope |
| `GET /who` | correlation id、当前租户（未选租户时为 `host`）、trace id |
| `GET /greeting` | `Sample:Greeting` 绑定出来的 Options 值 |
| `GET /boom` | 抛异常，由 `UseAtriumPipeline()` 的异常中间件写成错误 envelope（500） |

带 `X-Correlation-Id` 请求头访问 `/who`，可以看到该 id 被沿用到响应中。

## 这个示例演示了什么

- **薄启动入口**：`Program.cs` 只创建宿主、指定唯一根模块、构建并运行；组合写在 `SampleHostModule`。
- **模块图**：`[DependsOn(typeof(AtriumAspNetCoreModule))]` 把校验、安全、多租户和 Web 层按依赖顺序带进来；不需要的 provider 一概不引用。
- **管线**：`UseAtriumPipeline()` 一行排好中间件；可选步骤按宿主注册了什么服务自动启用。
- **响应约定**：`AtriumResult` / `AtriumApiEnvelope` 统一成功与失败的形状；异常不回传堆栈。
- **Options**：`AddAtriumOptions<SampleOptions>(configuration)` 绑定 `Sample:Greeting` 并在启动时校验，配置非法则拒绝启动。

生产用法还要接持久层（QuickSql）、缓存 provider（QuickRedis）、认证授权与审计，按 README 的能力清单逐项加模块；本示例刻意不接这些，保证离线可跑。
