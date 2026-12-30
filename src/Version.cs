// SageFramePacer, 2026. GPL-3.0-or-later.
using System.Reflection;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle("Sage Frame Pacer")]
[assembly: AssemblyDescription("Independent render pacing for four Windows SAGE games")]
[assembly: AssemblyProduct("Sage Frame Pacer")]
[assembly: AssemblyVersion("0.2.0.0")]
[assembly: AssemblyFileVersion("0.2.0.1")]
[assembly: AssemblyInformationalVersion(SageFramePacer.Release.Version)]
[assembly: ComVisible(false)]

namespace SageFramePacer
{
    internal static class Release
    {
        public const string Version = "0.2.0-beta.1";
    }
}
