using System.Reflection;
using System.Runtime.InteropServices;

// The one place the version lives. It shows in Settings › General, in the exe's Properties › Details, and in
// the name of the zip that "build.ps1 -Package" makes. To release: bump it here, add a CHANGELOG.md entry,
// commit, and tag the commit vX.Y.Z (see README › Versions).
//
// Semantic versioning: MAJOR.MINOR.PATCH
//   PATCH  bug fixes only
//   MINOR  new features or settings, nothing removed
//   MAJOR  something that used to work is changed or gone (e.g. Chroniva.ini can't be read by the old version)

[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: AssemblyInformationalVersion("1.0.0")]

[assembly: AssemblyTitle("Chroniva")]
[assembly: AssemblyProduct("Chroniva")]
[assembly: AssemblyDescription("A focus timer that lives in the Windows 11 taskbar")]
[assembly: AssemblyCompany("dcop7")]
[assembly: AssemblyCopyright("Copyright (c) 2026 dcop7. MIT License. https://github.com/dcop7/chroniva")]
[assembly: ComVisible(false)]
