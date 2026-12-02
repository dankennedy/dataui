namespace DataUi.Core.Results;

/// <summary>Describes one column of a result set as reported by the provider.</summary>
public sealed record ResultColumn(int Ordinal, string Name, string DataTypeName, Type ClrType);
