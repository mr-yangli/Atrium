using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using QuickSql;
using QuickSql.Metadata;
using Atrium.Data;
using Atrium.QuickSql;

namespace Atrium.Core.Tests;

/// <summary>Tenant owned document used to observe isolation behavior on a real database.</summary>
[Table("TestDoc")]
sealed class TestDoc : IFullAudited, ITenantEntity
{
    [Key]
    public long Id { get; set; }

    public long? TenantId { get; set; }

    public string Title { get; set; } = "";

    public bool IsDeleted { get; set; }

    public DateTime? DeletedAt { get; set; }

    public DateTime CreationTime { get; set; }

    public string? CreatorId { get; set; }

    public DateTime? ModificationTime { get; set; }

    public string? ModifierId { get; set; }

    [ConcurrencyToken]
    [DefaultValue(0)]
    public int Version { get; set; }
}

/// <summary>Session wrapper over the test document, used for the tracked write paths.</summary>
sealed class TestDataDbContext(QuickSqlOrm orm, IServiceProvider services) : AtriumDbContext(orm, services)
{
    public DbSet<TestDoc> Docs => Set<TestDoc>();
}

/// <summary>Tells the ORM this test module owns the document entity, as a business module would.</summary>
sealed class TestDocSchemaContributor : Atrium.QuickSql.IQuickSqlSchemaContributor
{
    public void RegisterEntities(QuickSqlOrm orm) => orm.Schemas.Contract<TestDoc>();
}
