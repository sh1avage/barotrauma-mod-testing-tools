using System;
using System.Runtime.CompilerServices;

// The plugin is compiled against publicized copies of the game's assemblies (tools/build.ps1), where every member is
// public. At run time .NET checks access against the real assemblies; this attribute tells it to let our assembly use
// their non-public members (DebugConsole's command list, for one). It is the route the game's plugin documentation
// describes (Plugins/PublicizedAssemblies.md): allowed, at our own risk, since non-public members change without notice.
// MonoMod.Utils (shipped with the game) declares a public copy of the attribute too; ours is used (CS0436).
#pragma warning disable CS0436
[assembly: IgnoresAccessChecksTo("BarotraumaCore")]
[assembly: IgnoresAccessChecksTo("Barotrauma")]
[assembly: IgnoresAccessChecksTo("DedicatedServer")]
#pragma warning restore CS0436

namespace System.Runtime.CompilerServices
{
    /// <summary>Recognised by the runtime by its full name in any assembly, so we declare it ourselves.</summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    internal sealed class IgnoresAccessChecksToAttribute : Attribute
    {
        public IgnoresAccessChecksToAttribute(string assemblyName)
        {
            AssemblyName = assemblyName;
        }

        public string AssemblyName { get; }
    }
}
