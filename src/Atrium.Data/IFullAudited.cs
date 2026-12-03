namespace Atrium.Data;

/// <summary>Combines creation, modification, and soft-delete auditing.</summary>
public interface IFullAudited : ICreationAudited, IModificationAudited, ISoftDelete;
