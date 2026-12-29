# Recompile CoreSkip.exe avec le compilateur fourni avec Windows.
$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
& "$net\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ "/win32manifest:$PSScriptRoot\app.manifest" `
    "/win32icon:$PSScriptRoot\icone.ico" "/resource:$PSScriptRoot\Fenetre.xaml,Fenetre.xaml" "/lib:$net,$net\WPF" `
    /r:Microsoft.CSharp.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Numerics.dll /r:System.Windows.Forms.dll `
    /r:System.Xaml.dll /r:WindowsBase.dll /r:PresentationCore.dll /r:PresentationFramework.dll `
    "/out:$PSScriptRoot\CoreSkip.exe" "$PSScriptRoot\Moteur.cs" "$PSScriptRoot\Fenetre.cs" "$PSScriptRoot\Test.cs" "$PSScriptRoot\PageTest.cs" "$PSScriptRoot\PageJournal.cs" "$PSScriptRoot\Demarrage.cs" "$PSScriptRoot\Processeur.cs" "$PSScriptRoot\Regles.cs"
exit $LASTEXITCODE
