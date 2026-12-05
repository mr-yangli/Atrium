namespace Atrium.AspNetCore;

/// <summary>Environments in which the API document and its UI are served.</summary>
public enum AtriumOpenApiMode
{
    /// <summary>Only when the host environment is Development, which is the default.</summary>
    Development = 0,

    /// <summary>In every environment. Use for an API whose document is meant to be public.</summary>
    Always = 1,

    /// <summary>Never through the pipeline; the host maps the document itself or not at all.</summary>
    Never = 2,
}
