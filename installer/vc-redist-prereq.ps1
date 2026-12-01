# Shared Visual C++ Redistributable prerequisite settings for the NSIS bootstrapper.
# PHP on Windows needs VCRUNTIME140.dll. PHP 8.6 is built with Visual Studio 2026 (VS18)
# and needs the v14.50 runtime or newer. Older PHP lines keep working with that same runtime.
$script:VcRedistInstallerUrl = 'https://aka.ms/vc14/vc_redist.x64.exe'
$script:VcRedistInstallerFileName = 'vc_redist.x64.exe'
$script:MinimumVcRedistVersion = [version]'14.50.0.0'
