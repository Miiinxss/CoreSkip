# Fabrique CoreSkip.exe et son installateur avec le compilateur fourni avec Windows.
$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$langues = Get-ChildItem "$PSScriptRoot\langues\*.lang" | ForEach-Object { "/resource:$($_.FullName),langue.$($_.BaseName)" }
$commun = @('/nologo', '/codepage:65001', '/target:winexe', '/platform:x64', '/optimize+', "/win32manifest:$PSScriptRoot\app.manifest", "/win32icon:$PSScriptRoot\icone.ico",
    "/lib:$net,$net\WPF", '/r:Microsoft.CSharp.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Numerics.dll', '/r:System.Windows.Forms.dll',
    '/r:System.Xaml.dll', '/r:WindowsBase.dll', '/r:PresentationCore.dll', '/r:PresentationFramework.dll') + $langues
$sources = 'Moteur', 'Fenetre', 'Test', 'PageTest', 'PageJournal', 'Demarrage', 'Processeur', 'Regles', 'Langue' | ForEach-Object { "$PSScriptRoot\$_.cs" }

& "$net\csc.exe" $commun "/resource:$PSScriptRoot\Fenetre.xaml,Fenetre.xaml" "/out:$PSScriptRoot\CoreSkip.exe" $sources
if ($LASTEXITCODE) { exit $LASTEXITCODE }
& "$net\csc.exe" $commun "/resource:$PSScriptRoot\installateur\Installateur.xaml,Installateur.xaml" "/resource:$PSScriptRoot\CoreSkip.exe,CoreSkip.exe" `
    "/out:$PSScriptRoot\CoreSkip-Setup.exe" "$PSScriptRoot\installateur\Installateur.cs" "$PSScriptRoot\Langue.cs"
exit $LASTEXITCODE
