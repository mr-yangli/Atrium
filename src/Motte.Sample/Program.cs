using Motte.AspNetCore;
using Motte.AspNetCore.Http;
using Motte.Modularity;
using Motte.MultiTenancy;
using Motte.Options;
using Motte.Results;
using Motte.Security;
using Microsoft.Extensions.Options;

// Motte quick-start 示例：一个不需要数据库、Redis、JWT 密钥就能跑起来的 Web 宿主。
//   · 根模块 SampleHostModule 只声明依赖 MotteAspNetCoreModule（组合放在模块，不放进 Program.cs）
//   · UseMottePipeline() 一行排好 correlation / 租户解析 / 异常处理等中间件
//   · 端点用 MotteResult + ToApiResult 输出统一 envelope，异常由框架 envelope 处理
//   · Options 从 Sample:Greeting 绑定并在启动时校验（配置错了就拒绝启动，而不是等第一个请求）
// 运行：dotnet run --project src/Motte.Sample/Motte.Sample.csproj

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMotteApplication<SampleHostModule>(builder.Configuration);
builder.Services.AddMotteOptions<SampleOptions>(builder.Configuration)
    .Validate(o => o.Greeting.Length is >= 1 and <= 120,
        "Sample:Greeting 长度必须在 1 到 120 之间。");

var app = builder.Build();

app.UseMottePipeline();

app.MapGet("/ping", (HttpContext context) =>
    MotteResult<string>.Success("pong").ToApiResult(context));

app.MapGet("/who", (HttpContext context, ICurrentTenant tenant, IMotteCorrelationIdProvider correlation) =>
    MotteResult<object>.Success(new
    {
        correlation = correlation.CorrelationId,
        tenant = tenant.Key ?? "host",
        trace = context.TraceIdentifier,
    }).ToApiResult(context));

app.MapGet("/greeting", (HttpContext context, IOptions<SampleOptions> options) =>
    MotteResult<string>.Success(options.Value.Greeting).ToApiResult(context));

// 演示统一异常 envelope：框架把异常映射成 500 + 稳定的错误码，不把堆栈回给调用方。
app.MapGet("/boom", (HttpContext _) =>
{
    throw new InvalidOperationException("演示用异常，不包含任何业务数据。");
});

await app.RunAsync();

[DependsOn(typeof(MotteAspNetCoreModule))]
sealed class SampleHostModule : MotteModule
{
    /// <summary>模块生命周期回调由宿主启动时触发；业务模块的种子、订阅等初始化放在这里。</summary>
    public override ValueTask OnApplicationInitializationAsync(
        MotteApplicationContext context,
        CancellationToken cancellationToken)
    {
        Console.WriteLine($"[Motte.Sample] 已初始化根模块 {context.StartupModuleType.Name}");
        return ValueTask.CompletedTask;
    }
}

/// <summary>对应配置节 Sample，启动时校验。</summary>
sealed class SampleOptions
{
    public string Greeting { get; set; } = "Hello from Motte";
}
