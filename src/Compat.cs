namespace System.Runtime.CompilerServices
{
    // Needed for the `unmanaged` generic constraint when compiling against the game's runtime assemblies.
    [AttributeUsage(AttributeTargets.All, Inherited = false)]
    internal sealed class IsUnmanagedAttribute : Attribute { }
}
