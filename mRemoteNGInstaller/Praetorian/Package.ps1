# Run in a Visual Studio x64 developer shell after building and testing Release.
param([Parameter(Mandatory)][string]$WixBin,[Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference='Stop'
$tools=(Resolve-Path -LiteralPath $WixBin).Path
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$id=Get-Content "$root/branding/PraetorianSystems/identity.json" -Raw | ConvertFrom-Json
$bin=(Resolve-Path "$root/mRemoteNG/bin/x64/Release").Path
$tests=(Resolve-Path "$root/mRemoteNGTests/bin/x64/Release").Path
if((Get-FileHash "$bin/mRemoteNG.dll").Hash -ne (Get-FileHash "$tests/mRemoteNG.dll").Hash){throw 'Test assembly dependency mismatch'}
if([Diagnostics.FileVersionInfo]::GetVersionInfo("$bin/mRemoteNG.exe").FileVersion -ne "$($id.productVersion).0"){throw 'Version mismatch'}
$work=(New-Item -ItemType Directory -Path $Destination).FullName
$payload=(New-Item -ItemType Directory -Path "$work/payload").FullName
foreach($rel in Get-Content -LiteralPath "$PSScriptRoot/payload.txt"){
    $to=Join-Path $payload $rel
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($to))
    Copy-Item -LiteralPath (Join-Path $bin $rel) -Destination $to
}
Copy-Item "$root/THIRD-PARTY-NOTICES.txt" "$payload/THIRD-PARTY-NOTICES.txt"
Copy-Item "$root/CREDITS.md" "$payload/CREDITS.txt"
Copy-Item "$root/COPYING.txt" "$payload/COPYING.txt"
Copy-Item "$root/RELEASE-NOTES.md" "$payload/Release-notes.txt"
$runtime=Get-Content "$payload/mRemoteNG.runtimeconfig.json" -Raw | ConvertFrom-Json
foreach($fx in $runtime.runtimeOptions.frameworks){
    if($fx.name -notin 'Microsoft.NETCore.App','Microsoft.WindowsDesktop.App' -or $fx.version -notmatch '^10\.0\.'){throw 'Unexpected runtime'}
    if([version]$fx.version -lt [version]'10.0.16'){$fx.version='10.0.16'}
}
$runtime | ConvertTo-Json -Depth 20 | Set-Content "$payload/mRemoteNG.runtimeconfig.json" -Encoding utf8
$description="$($id.productName) - $($id.edition) - $($id.productVersion) $($id.architecture)"
Copy-Item "$PSScriptRoot/Product.wxs" $work
Push-Location $work
try {
 & cl.exe /nologo /O2 /EHsc /MT /LD "$PSScriptRoot/DetectRuntime.cpp" /link /MACHINE:X64 /OUT:DetectRuntime.dll
 if($LASTEXITCODE){throw 'Runtime detector compilation failed'}
 & "$tools/heat.exe" dir $payload -nologo -ag -srd -sfrag -sreg -scom -dr INSTALLDIR -cg Payload -var var.HarvestPath -out Harvest.wxs
 if($LASTEXITCODE){throw 'heat failed'}
 [xml]$doc=Get-Content Harvest.wxs -Raw
 $ns=$doc.DocumentElement.NamespaceURI
 $launcher=@($doc.GetElementsByTagName('File',$ns)|Where-Object {$_.Source -ceq '$(var.HarvestPath)\mRemoteNG.exe'})
 if($launcher.Count -ne 1){throw 'Unexpected application entry point'}
 $s=$doc.CreateElement('Shortcut',$ns)
 foreach($pair in @(@('Id','LaunchEditor'),@('Name','$(var.ProductName)'),@('Directory','EditionMenu'),@('Description','$(var.Description)'),@('Advertise','yes'),@('Icon','mRemoteNG.exe'),@('IconIndex','0'),@('WorkingDirectory','INSTALLDIR'))){$s.SetAttribute($pair[0],$pair[1])}
 # Match ProgramRoot.AppUserModelId so Start and the running window share an identity.
 $appId=$doc.CreateElement('ShortcutProperty',$ns)
 $appId.SetAttribute('Key','System.AppUserModel.ID')
 $appId.SetAttribute('Value','PraetorianSystems.mRemoteNG')
 [void]$s.AppendChild($appId)
 [void]$launcher[0].AppendChild($s)
 # Two advertised shortcuts, both owned by the launcher component. No wildcard cleanup.
 $desktop=$s.CloneNode($true)
 $desktop.SetAttribute('Id','LaunchDesktop')
 $desktop.SetAttribute('Directory','DesktopFolder')
 $desktop.SetAttribute('Name','$(var.ProductName) - $(var.Publisher)')
 [void]$launcher[0].AppendChild($desktop)
 # A local SQL authorization must never survive a new launcher or removal.
 $binding=$doc.CreateElement('RemoveFile',$ns)
 $binding.SetAttribute('Id','ClearSqlRowVersionBinding')
 $binding.SetAttribute('Name','mRemoteNG.SqlRowVersion.sha256')
 $binding.SetAttribute('On','both')
 [void]$launcher[0].ParentNode.AppendChild($binding)
 $removeMenu=$doc.CreateElement('RemoveFolder',$ns)
 $removeMenu.SetAttribute('Id','RemoveEditionMenu')
 $removeMenu.SetAttribute('Directory','EditionMenu')
 $removeMenu.SetAttribute('On','uninstall')
 [void]$launcher[0].ParentNode.AppendChild($removeMenu)
 $native=@($doc.GetElementsByTagName('File',$ns) | Where-Object { $_.Source -like '*\native\e_sqlite3.dll' })
 if($native.Count -ne 3){throw 'Review the SQLite runtime inventory'}
 # Keep the native PE file versions. Do not synthesize a language absent from the binaries.
 $doc.Save((Join-Path $PWD 'Harvest.wxs'))
 & "$tools/candle.exe" -nologo -arch x64 "-dHarvestPath=$payload" "-dProductName=$($id.productName)" "-dProductVersion=$($id.productVersion)" "-dPublisher=$($id.publisher)" "-dDescription=$description" Product.wxs Harvest.wxs
 if($LASTEXITCODE){throw 'candle failed'}
 # Defer ICE validation to Smoke after setting the native neutral language.
 & "$tools/light.exe" -nologo -sval -ext "$tools/WixUIExtension.dll" -cultures:en-us -out "mRemoteNG-$($id.productVersion)-x64.msi" Product.wixobj Harvest.wixobj *> link.log
 if($LASTEXITCODE){Get-Content link.log -Tail 8;throw 'light failed'}
$msi=(Resolve-Path "mRemoteNG-$($id.productVersion)-x64.msi").Path
 $installer=New-Object -ComObject WindowsInstaller.Installer
 $database=$installer.OpenDatabase($msi,1)
 $metadata=foreach($file in $native){
    $key=$file.GetAttribute('Id')
    if($key -notmatch '^fil[A-Za-z0-9_]+$'){throw 'Invalid SQLite file id'}
    $path=$file.Source.Replace('$(var.HarvestPath)',$payload)
    $version=$installer.FileVersion($path,$false)
    if($version -ne '3.54.0.0' -or $installer.FileVersion($path,$true)){throw 'Review changed SQLite version or language'}
    $read=$database.OpenView("SELECT ``Version``, ``Language`` FROM ``File`` WHERE ``File``='$key'")
    $read.Execute()
    $record=$read.Fetch()
    if(!$record -or $record.StringData(1) -ne $version -or $record.StringData(2)){throw 'Unexpected native metadata'}
    $read.Close()
    $change=$database.OpenView("UPDATE ``File`` SET ``Language``='0' WHERE ``File``='$key'")
    $change.Execute()
    $change.Close()
    $read.Execute()
    $record=$read.Fetch()
    if($record.StringData(1) -ne $version -or $record.StringData(2) -cne '0'){throw 'SQLite metadata readback failed'}
    $read.Close()
    foreach($object in @($record,$read,$change)){[void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($object)}
    [pscustomobject]@{File=$key;Source=$file.Source;SHA256=(Get-FileHash $path).Hash;Version=$version;Language='0'}
 }
 $database.Commit()
 [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($database)
 [GC]::Collect()
 [GC]::WaitForPendingFinalizers()
 $rows=@($metadata | Where-Object {$_ -and $_.Version -eq '3.54.0.0'})
 if($rows.Count -ne 3){throw 'Expected three native records'}
 $rows | Export-Csv sqlite.csv -NoTypeInformation
 & "$tools/smoke.exe" -nologo -wx $msi *> validation.log
 if($LASTEXITCODE -or ((Get-Content validation.log -Raw).Trim() -ne (Split-Path $msi -Leaf))){Get-Content validation.log -Tail 10;throw 'Final MSI validation failed'}

}finally{Pop-Location}



