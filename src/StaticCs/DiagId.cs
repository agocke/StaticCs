namespace StaticCs;

public enum DiagId
{
    ClosedEnumConversion = 1,
    SwitchOnClosedSuppress = 2,
    ClassOrRecordMustBeClosed = 3,
    NoDefaultInSafeContext = 4,
    NoDefaultTypeArgument = 5,
    UninitializedNoDefaultMember = 6,
}

public static class DiagUtils
{
    private const string DiagPrefix = "STATICCS";

    public static string ToIdString(this DiagId id) => $"{DiagPrefix}{(int)id:D3}";
}
