using System;

namespace StaticCs
{
    [AttributeUsage(
        AttributeTargets.Class
            | AttributeTargets.Struct
            | AttributeTargets.Enum
            | AttributeTargets.Interface
            | AttributeTargets.Delegate
            | AttributeTargets.GenericParameter,
        Inherited = false
    )]
    internal sealed class NoDefaultAttribute : Attribute { }
}
