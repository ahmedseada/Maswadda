namespace Maswadda.Domain.Enums;

/// <summary>Indicates how an item's primary payload is stored.</summary>
public enum StorageMode
{
    Inline = 0,
    VaultManaged = 1,
    ExternalLinked = 2
}
