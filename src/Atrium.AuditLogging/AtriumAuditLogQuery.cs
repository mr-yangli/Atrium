using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using QuickSql;
using Atrium.Data;
using Atrium.Id;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.QuickSql;
using Atrium.Security;
using Atrium.Uow;

namespace Atrium.AuditLogging;

/// <summary>Filter for reading audit entries back.</summary>
/// <param name="FromUtc">Inclusive lower bound on execution time.</param>
/// <param name="ToUtc">Exclusive upper bound on execution time.</param>
/// <param name="ActorId">Actor identifier, when narrowing to one subject.</param>
/// <param name="Action">Exact action name, when narrowing to one operation.</param>
/// <param name="Take">Page size.</param>
/// <param name="Skip">Rows to skip.</param>
public readonly record struct AtriumAuditLogQuery(
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    string? ActorId = null,
    string? Action = null,
    int Take = 50,
    int Skip = 0);
