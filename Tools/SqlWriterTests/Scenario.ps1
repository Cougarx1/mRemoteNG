# Internal child process of Run.ps1. Use only the disposable image created there.
param([string]$scenario)
$ErrorActionPreference='Stop'
$db=$env:MRNG_TEST_CATALOG
$work=Join-Path ([IO.Path]::GetTempPath()) $db
$bin=Join-Path $work 'image'
if($db -cnotmatch '^PathBCompat_[a-f0-9]{32}$' -or
   $scenario -cnotmatch '^(bind|crud|order|inherit|safety|recovery|concurrent|permissions|versions|exit|reload|protected|peer-(same|disjoint|insert|deleteEdit|delete))$'){
    throw 'Run through Run.ps1 with a generated fixture'
}
Set-Location -LiteralPath $work
[Environment]::CurrentDirectory=$work
if((Get-FileHash "$bin/mRemoteNG.dll").Hash -cne $env:MRNG_TEST_DLL){throw 'Image mismatch'}
. "$PSScriptRoot/Fixture.ps1" $bin $db
$Version='writer'
$c=Conn $db
function Get-LabDigest {
 $cmd=$c.DbCommand("SELECT (SELECT * FROM tblCons ORDER BY ConstantID FOR JSON PATH,INCLUDE_NULL_VALUES) AS conns,(SELECT * FROM tblRoot FOR JSON PATH,INCLUDE_NULL_VALUES) AS rootrow,(SELECT * FROM tblUpdate FOR JSON PATH,INCLUDE_NULL_VALUES) AS dates,(SELECT * FROM tblExternalTools ORDER BY ID FOR JSON PATH,INCLUDE_NULL_VALUES) AS tools FOR JSON PATH")
 try{$reader=$cmd.ExecuteReader();$sb=[Text.StringBuilder]::new();while($reader.Read()){[void]$sb.Append($reader.GetString(0))};$reader.Dispose();[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($sb.ToString())))}finally{$cmd.Dispose()}
}
try{
 if((Scalar $c "SELECT CONVERT(int,SERVERPROPERTY('IsLocalDB'))") -ne 1 -or (Scalar $c 'SELECT DB_NAME()') -ne $db){throw 'Lab guard'}
 $before=Get-LabDigest
 $can=Scalar $c "SELECT MIN(allowed) FROM (SELECT HAS_PERMS_BY_NAME(t.tab,'OBJECT',p.act) AS allowed FROM (VALUES ('dbo.tblRoot'),('dbo.tblCons'),('dbo.tblUpdate'))t(tab) CROSS JOIN (VALUES('SELECT'),('INSERT'),('UPDATE'),('DELETE'))p(act)) a"
 if($can -ne 1){throw 'Permissions control failed'}
 $opts=$app.GetType('mRemoteNG.Properties.OptionsDBsPage',$true).GetProperty('Default').GetValue($null)
 $opts.SettingsKey=$db;$opts.Reload();$opts.SQLHost=$server;$opts.SQLDatabaseName=$db;$opts.SQLServerType='mssql';$opts.SQLUser='';$opts.SQLPass='';$opts.UseSQLServer=$true;$opts.SQLReadOnly=$false;$opts.SQLTrustedCertificateHost=$server
 if($opts.SQLReadOnly -or $opts.SQLDatabaseName -ne $db -or $opts.SQLHost -ne $server){throw 'Wrong settings'}
 $local=[mRemoteNG.Config.DataProviders.FileDataProvider]::new("$work/ux-local-$Version.xml")
 $ser=[mRemoteNG.Config.Serializers.ConnectionSerializers.Sql.LocalConnectionPropertiesXmlSerializer]::new()
 $loader=[mRemoteNG.Config.Connections.SqlConnectionsLoader]::new($ser,$local)
 $dir=Split-Path $app.Location
 $path=Join-Path $dir 'mRemoteNG.SqlRowVersion.sha256'
 $flags=[Reflection.BindingFlags]'NonPublic,Instance'
 function Node($tree,$id='fixture-child'){return $tree.GetRecursiveChildList()|Where-Object ConstantID -ceq $id}
 function Assert-Lab($ok,$msg){if(!$ok){throw $msg}}
 function Writable($tree){return $null -ne $tree.RootNodes[0].GetType().GetProperty('VersionedStore',$flags).GetValue($tree.RootNodes[0])}
 function Save-Tree($tree){ $out=$saver.SaveWithOutcome($tree,'').ToString();if($out -ne 'DatabaseSaved'){throw "Save result $out"}}
 function Result($step,$data){[ordered]@{step=$step;utc=[DateTime]::UtcNow.ToString('o');pid=$PID;data=$data}|ConvertTo-Json -Depth 5 -Compress|Tee-Object "$Version-$scenario.jsonl" -Append}
 Result binary (Get-FileHash $app.Location).Hash
 Assert-Lab ((Scalar $c "SELECT COUNT(*) FROM dbo.tblCons WHERE Hostname='fixture.invalid' AND ConstantID='fixture-child' AND DomainName='Sentinel'") -eq 1) 'Marker'
 $saver=[mRemoteNG.Config.Connections.SqlConnectionsSaver]::new([mRemoteNG.Security.SaveFilter]::new($false),$ser,$local)
 if($scenario -eq 'bind'){
  if(Test-Path $path){throw 'Unexpected policy already exists'}
  $tree=$loader.Load()
  Assert-Lab (!(Writable $tree)) 'Unqualified was writable'
  Assert-Lab ($saver.SaveWithOutcome($tree,'').ToString() -eq 'Rejected') 'Guard'
  Result noPolicy 'Rejected'
$pin=(& "$bin/mRemoteNG.exe" --sql-binding-fingerprint $server $db | Out-String).Trim()
  Assert-Lab ($LASTEXITCODE -eq 0 -and $pin -cmatch '^[A-F0-9]{64}$') 'Fingerprint command failed'
  Assert-Lab ($before -ceq (Get-LabDigest)) 'Inspection changed data'
  foreach($invalid in @(('0'*64),('A'*64))){
   try{
    $invalid|Set-Content -Encoding ascii $path
    $read=$loader.Load()
    Assert-Lab (!(Writable $read)) 'Unmatched binding writable'
    Assert-Lab ($saver.SaveWithOutcome($read,'').ToString() -eq 'Rejected') 'Unmatched binding saved'
   }finally{
    if([IO.File]::ReadAllText($path).Trim() -ceq $invalid){Remove-Item -LiteralPath $path}
   }
  }
  Result invalidPolicy 'Zero and incorrect fingerprints rejected on load and save'

  $pin|Set-Content -Encoding ascii $path
 }
 $tree=$loader.Load()
 if(!(Writable $tree)){
  $root=$tree.RootNodes[0]
  $table=[mRemoteNG.Config.DataProviders.SqlDataProvider]::new($c).Load()
  $table.PrimaryKey=@($table.Columns['ConstantID'])
  $store=$app.GetType('mRemoteNG.Config.Connections.SqlRowVersionStore',$true)
  $dummy=$store.GetMethod('Capture',[Reflection.BindingFlags]'NonPublic,Static').Invoke($null,@($root,$c.DbConnection(),$table))
  throw 'Not writable'
 }
 Result loaded @{writable=(Writable $tree);version=($tree.RootNodes[0].GetType().GetProperty('SqlRootStoredVersionBaseline',$flags).GetValue($tree.RootNodes[0])).ToString()}
 if($scenario -in 'bind','probe'){
  Save-Tree $tree
  Assert-Lab ((Get-LabDigest) -ceq $before) 'Unexpected writes'
  Result noOp 'Unchanged'
 }

 function KeyValue($num){[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes("synthetic-$num-$db"))).Substring(0,21)}
 function Confirm-Passwords($target){
  Assert-Lab ($target.Password -ceq (KeyValue 1) -and $target.VNCProxyPassword -ceq (KeyValue 2) -and $target.RDGatewayPassword -ceq (KeyValue 3)) 'Credential round trip'
 }
 function CredHash {Scalar $c "SELECT CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT Password,VNCProxyPassword,RDGatewayPassword FROM tblCons WHERE ConstantID='fixture-child' FOR JSON PATH)),2)"}
 function RootHash {Scalar $c "SELECT CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM tblRoot FOR JSON PATH)),2)"}
 function Check-Extensions {Assert-Lab ((Scalar $c "SELECT COUNT(*) FROM tblCons WHERE DomainName='Sentinel' AND RDGatewayExternalCredentialProvider='Lab' AND RDGatewayUserViaAPI='Lab'") -eq 2) 'Extension fields altered'}
 if($scenario -eq 'crud'){
  $rootHash=RootHash
  $child=Node $tree
  $child.Password=KeyValue 1
  $child.VNCProxyPassword=KeyValue 2
  $child.RDGatewayPassword=KeyValue 3
  $child.Name="First-$Version"
  $entry=[mRemoteNG.Connection.ConnectionInfo]::new('lab-new')
  $entry.Name='Created Ω'
  $entry.Hostname='probe.invalid'
  $entry.EnvironmentTags='abc-Δ'
  $folder=Node $tree 'fixture-folder'
  $folder.AddChild($entry)
  Save-Tree $tree
  $sid=Scalar $c "SELECT ID FROM tblCons WHERE ConstantID='lab-new'"
  $cred=CredHash
  $tree=$loader.Load()
  $node=Node $tree 'lab-new'
  Assert-Lab ($sid -gt 0 -and $node.Name -ceq 'Created Ω' -and $node.EnvironmentTags -ceq 'abc-Δ' -and $node.Parent.ConstantID -ceq 'fixture-folder') 'Creation failed'
  Confirm-Passwords (Node $tree)
  Result create 'Identity, parent, Unicode, credentials restored'
  $node.Name='Renamed Δ'
  $node.SetParent($tree.RootNodes[0])
  (Node $tree).Description='New description Δ'
  Save-Tree $tree
  $tree=$loader.Load();$node=Node $tree 'lab-new'
  Assert-Lab ($node.Name -ceq 'Renamed Δ' -and $node.Parent.ConstantID -ceq '0' -and (Node $tree).Description -ceq 'New description Δ' -and (Scalar $c "SELECT ID FROM tblCons WHERE ConstantID='lab-new'") -eq $sid) 'Edit or move'
  Check-Extensions
  Result edit 'Renamed, reparented, identity and unknown columns preserved'
  $node.Parent.RemoveChild($node)
  Save-Tree $tree
  $tree=$loader.Load()
  Assert-Lab (!(Node $tree 'lab-new') -and (RootHash) -ceq $rootHash -and (CredHash) -ceq $cred) 'Delete, root or ciphertext'
  Confirm-Passwords (Node $tree)
  Check-Extensions
  Result delete 'Deleted, root and untouched ciphertext unchanged'
 }


 function Expect-Failure($name,$action,$pattern) {
  $start=Get-LabDigest
  $caught=$null
  try{& $action}catch{$caught=$_.Exception.GetBaseException()}
  Assert-Lab ($null -ne $caught -and $caught.GetType().Name -match $pattern) "$name failure was unexpected: $caught"
  Assert-Lab ((Get-LabDigest) -ceq $start) "$name mutated DB"
  Result $name $caught.GetType().Name
 }
 if($scenario -eq 'safety'){
  $t=$loader.Load()
  $t.RootNodes[0].Name='Renamed'
  Expect-Failure rootName {Save-Tree $t} '^DataException$'
  $t=$loader.Load()
  $t.RootNodes[0].PasswordString='synthetic-root-change'
  Expect-Failure rekey {Save-Tree $t} '^DataException$'
  $t=$loader.Load()
  (Node $t).Name=('x'*129)
  Expect-Failure tooLong {Save-Tree $t} 'DataException|SqlException'
  $t=$loader.Load()
  (Node $t).OverrideAliasPort=$true
  Assert-Lab ($saver.SaveWithOutcome($t,'').ToString() -eq 'Rejected') 'Alias'
  $opts.SQLReadOnly=$true
  Assert-Lab (!(Writable ($loader.Load())) -and $saver.SaveWithOutcome($tree,'').ToString() -eq 'Rejected') 'Read only'
  $opts.SQLReadOnly=$false
  Result protection 'Read-only and alias refused'
  $t=$loader.Load()
  (Node $t).Name='Drift'
  Exec $c 'ALTER TABLE dbo.tblCons ADD LabDrift int NULL'
  try{
   Expect-Failure schemaDrift {Save-Tree $t} 'DataException|SqlWriterException|DBConcurrencyException'
   Assert-Lab (!(Writable ($loader.Load()))) 'Drift still writable'
  }finally{Exec $c 'ALTER TABLE dbo.tblCons DROP COLUMN LabDrift'}
  Exec $c "UPDATE dbo.tblRoot SET Name='Temporary'"
  try{ Expect-Failure changedRoot {Save-Tree $t} 'DBConcurrencyException' }finally{Exec $c "UPDATE dbo.tblRoot SET Name='Synthetic root'"}
  $t=$loader.Load()
  (Node $t).Name='pending'
  $pin=Get-Content $path
  try{
    ('0'*64)|Set-Content $path
    Expect-Failure revokedBinding {Save-Tree $t} 'SqlWriterException'
  }finally{$pin|Set-Content $path}
 }
 if($scenario -eq 'recovery'){
  $entry=Node $tree
  $entry.Name="Rollback-$Version"
  $hook=$saver.GetType().GetProperty('Commit',$flags)
  $hook.SetValue($saver,[Action[System.Data.Common.DbTransaction]]{param($tx) throw [IO.IOException]::new('before commit')})
  Expect-Failure rollback {Save-Tree $tree} 'IOException'
  Assert-Lab ($entry.Name -ceq "Rollback-$Version") 'Pending lost'
  $hook.SetValue($saver,[Action[System.Data.Common.DbTransaction]]{param($tx) $tx.Commit();throw [IO.IOException]::new('lost ack')})
  $lost=$false
  try{Save-Tree $tree}catch{$lost=$_.Exception.GetBaseException() -is [IO.IOException]}
  Assert-Lab ($lost -and (Node ($loader.Load())).Name -ceq "Rollback-$Version") 'Expected lost ACK'
  $committed=Get-LabDigest
  Save-Tree $tree
  Assert-Lab ((Get-LabDigest) -ceq $committed) 'Replayed uncertain commit'
  Result ack 'Reconciled without any second write'
 }
 if($scenario -eq 'inherit'){
  $folder=Node $tree 'fixture-folder'
  $child=Node $tree
  $folder.Password=KeyValue 4
  $child.Inheritance.Password=$true
  $cred=CredHash
  Save-Tree $tree
  $tree=$loader.Load()
  Assert-Lab ((Node $tree).Password -ceq (KeyValue 4) -and (CredHash) -ceq $cred) 'Inherited secret copied'
  (Node $tree 'fixture-folder').Password=KeyValue 5
  Save-Tree $tree
  $tree=$loader.Load()
  Assert-Lab ((Node $tree).Password -ceq (KeyValue 5) -and (CredHash) -ceq $cred) 'Inherited edit'
  (Node $tree).Inheritance.Password=$false
  Save-Tree $tree
  Confirm-Passwords (Node ($loader.Load()))
  Assert-Lab ((CredHash) -ceq $cred) 'Child raw credential rewritten'
  Result inheritance 'Parent changes effective only and switching back restores local credential'
 }


 if($scenario -like 'peer-*'){
   $mode=$scenario.Substring(5)
   switch($mode){
    same {(Node $tree).Name="Peer-$Version"}
    disjoint {(Node $tree).Name="Other-$Version"}
    insert {$new=[mRemoteNG.Connection.ConnectionInfo]::new('peer-added');$new.Name='Added';$new.Hostname='added.invalid';(Node $tree 'fixture-folder').AddChild($new)}
    delete {$entry=Node $tree 'peer-added';$entry.Parent.RemoveChild($entry)}
    deleteEdit {(Node $tree 'peer-added').Name="Updated-$Version"}
    default {throw 'Bad mode'}
   }
   Save-Tree $tree
   Result peerSaved (Get-LabDigest)
 }
 if($scenario -eq 'concurrent'){
  $svc=[mRemoteNG.App.Runtime]::ConnectionsService
  $svc.GetType().GetProperty('UsingDatabase').SetValue($svc,$true)
  foreach($mode in 'same','disjoint','insert','deleteEdit','delete'){
    $t=$loader.Load()
    $svc.GetType().GetProperty('ConnectionTreeModel').SetValue($svc,$t)
    $check=[mRemoteNG.Config.Connections.Multiuser.SqlConnectionsUpdateChecker]::new()
    try {
     Assert-Lab (!$check.IsUpdateAvailable()) 'False update'
     switch($mode){
      same {(Node $t).Name='Local pending'}
      disjoint {(Node $t 'fixture-folder').Name='Local folder'}
      insert {$f=Node $t 'fixture-folder'; $f.Parent.RemoveChild($f)}
      delete {(Node $t 'peer-added').Name='Pending'}
      deleteEdit {$entry=Node $t 'peer-added';$entry.Parent.RemoveChild($entry)}
     }
     $old=Get-LabDigest
     & "$PSHOME/pwsh.exe" -NoProfile -NonInteractive -STA -File $PSCommandPath "peer-$mode" *> "$Version-peer-$mode.log"
     if($LASTEXITCODE){throw "Peer $mode"}
     Assert-Lab ($old -cne (Get-LabDigest)) 'Peer change missing'
     Assert-Lab ($check.IsUpdateAvailable()) 'No refresh signal'
     Expect-Failure "race-$mode" {Save-Tree $t} 'DBConcurrencyException'
    }finally{$check.Dispose()}
  }
  Result fresh 'Five verified peer writes, five stale conflicts, five refresh signals'
 }


 if($scenario -eq 'permissions'){
  $query=$app.GetType('mRemoteNG.Config.Connections.SqlRowVersionLayout',$true).GetField('Inspect',[Reflection.BindingFlags]'Static,NonPublic').GetRawConstantValue()
  $guest=Conn $db
  try{
   Exec $guest "BEGIN TRANSACTION; CREATE USER [SyntheticReader] WITHOUT LOGIN; EXECUTE AS USER='SyntheticReader'"
   Assert-Lab ((Scalar $guest 'SELECT USER_NAME()') -eq 'SyntheticReader') 'Restricted context'
   Assert-Lab ((Scalar $guest "SELECT ISNULL(HAS_PERMS_BY_NAME('dbo.tblCons','OBJECT','UPDATE'),0)") -eq 0) 'Permission control'
   $result=Scalar $guest $query
   Assert-Lab ($null -eq $result) 'Capability gate accepted missing rights'
   Result restricted 'Probe denied, no grants modified'
   Exec $guest @"
REVERT;
CREATE USER [SyntheticWriter] WITHOUT LOGIN;
GRANT SELECT, VIEW DEFINITION ON dbo.tblRoot TO SyntheticWriter;
GRANT SELECT, VIEW DEFINITION, INSERT, UPDATE ON dbo.tblUpdate TO SyntheticWriter;
GRANT SELECT, VIEW DEFINITION, INSERT, UPDATE, DELETE ON dbo.tblCons TO SyntheticWriter;
GRANT SELECT ON dbo.tblExternalTools TO SyntheticWriter;
EXECUTE AS USER='SyntheticWriter';
"@
   Assert-Lab ((Scalar $guest $query) -cmatch '^[A-F0-9]{64}$') 'Minimal grants rejected'
   Assert-Lab ((Scalar $guest "SELECT COUNT_BIG(*) FROM dbo.tblRoot WITH (HOLDLOCK)") -eq 1) 'Root lock'
   Assert-Lab ((Scalar $guest "SELECT SUM(HAS_PERMS_BY_NAME(t,'OBJECT',p)) FROM (VALUES('dbo.tblRoot','UPDATE'),('dbo.tblRoot','INSERT'),('dbo.tblRoot','DELETE'),('dbo.tblUpdate','DELETE')) d(t,p)") -eq 0) 'Excess rights'
   Exec $guest "UPDATE dbo.tblUpdate SET LastUpdate=GETUTCDATE(); IF @@ROWCOUNT=0 INSERT dbo.tblUpdate VALUES(GETUTCDATE()); UPDATE dbo.tblCons SET Name=N'Grant check' WHERE ConstantID=N'fixture-child';"
   Assert-Lab ((Scalar $guest "SELECT COUNT(*) FROM dbo.tblCons WHERE Name=N'Grant check'") -eq 1) 'Limited writer DML'
   Exec $guest "REVERT; DENY UPDATE ON dbo.tblCons (Name) TO SyntheticWriter; EXECUTE AS USER='SyntheticWriter';"
   Assert-Lab ((Scalar $guest $query) -is [DBNull]) 'Column denial ignored'
   Result leastPrivilege 'Root read only, marker insert/update, row edit and column denial verified'
  }finally{try{Exec $guest 'REVERT; IF @@TRANCOUNT>0 ROLLBACK;'}finally{$guest.Dispose()}}
 }
 if($scenario -eq 'exit'){
# Redirect only the fixture process's display-state provider. Fail before Apply on mismatch.
$displayService=[mRemoteNG.App.Runtime]::ConnectionsService
$field=$displayService.GetType().GetField('_localConnectionPropertiesDataProvider',[Reflection.BindingFlags]'NonPublic,Instance')
$displayProvider=[mRemoteNG.Config.DataProviders.FileDataProvider]::new((Join-Path $work "display-$PID.xml"))
$field.SetValue($displayService,$displayProvider)
if(![object]::ReferenceEquals($field.GetValue($displayService),$displayProvider)){throw 'Display-state provider not isolated'}
"Fixture display-state provider isolated for PID $PID"
  $svc=[mRemoteNG.App.Runtime]::ConnectionsService
  $svc.GetType().GetProperty('UsingDatabase').SetValue($svc,$true)
  $svc.GetType().GetProperty('ConnectionTreeModel').SetValue($svc,$tree)
  $svc.IsConnectionsFileLoaded=$true
  $entry=[mRemoteNG.Connection.ConnectionInfo]::new('exit-probe')
  $entry.Name='Save on exit'
  $entry.Hostname='exit.invalid'
  (Node $tree 'fixture-folder').AddChild($entry)
  $svc.NoteMutation('Name')
  $saved=$svc.SaveConnectionsForExit($true)
  Assert-Lab ($saved.ToString() -eq 'DurableSaved' -and !$svc.HasUnsavedChanges) "Exit did not save: $saved"
  Assert-Lab ((Node ($loader.Load()) 'exit-probe').Name -ceq 'Save on exit') 'Exit did not persist'
  $entry.Parent.RemoveChild($entry)
  $svc.NoteMutation('Name')
  $saved=$svc.SaveConnectionsForExit($true)
  Assert-Lab ($saved.ToString() -eq 'DurableSaved' -and !$svc.HasUnsavedChanges) "Exit did not save deletion: $saved"
  Assert-Lab (!(Node ($loader.Load()) 'exit-probe')) 'Deleted child came back'
  Result exit 'Save on close and delete on close both durable and clean'
 }
 if($scenario -eq 'reload'){
  Assert-Lab (!(Node $tree 'exit-probe')) 'Deleted child came back after restart'
  Confirm-Passwords (Node $tree)
  Check-Extensions
  Result reload 'Fresh process verified deletion, extension fields and three secrets'
 }
 if($scenario -eq 'versions'){
  $old=Scalar $c 'SELECT ConfVersion FROM tblRoot'
  try{
    Exec $c "UPDATE tblRoot SET ConfVersion='3.1'"
    $viewer=$loader.Load()
    Assert-Lab (!(Writable $viewer) -and $saver.SaveWithOutcome($viewer,'').ToString() -eq 'Rejected') 'Legacy 3.1 writable'
    Exec $c "UPDATE tblRoot SET ConfVersion='3.7'"
    Expect-Failure unsupported {$null=$loader.Load()} 'DataException'
    Exec $c "UPDATE tblRoot SET ConfVersion='3.6'"
    $t=$loader.Load()
    Assert-Lab (Writable $t) '3.6 not supported'
    $rh=RootHash
    (Node $t).Description='Version 3.6 synthetic - Ω'
    Save-Tree $t
    $t=$loader.Load()
    Assert-Lab ((Node $t).Description -ceq 'Version 3.6 synthetic - Ω' -and (RootHash) -ceq $rh) '3.6 changed root or lost edit'
    Result versions 'Reduced 3.1 viewer, 3.7 rejected, 3.6 edit and reload with exact root preserved'
  }finally{Assert-Lab ($old -eq '3.2') 'unexpected version';Exec $c "UPDATE tblRoot SET ConfVersion='3.2'"}
 }


 if($scenario -eq 'order'){
  Exec $c "UPDATE tblCons SET PositionID=PositionID*10 WHERE ConstantID IN ('fixture-folder','fixture-child')"
  $t=$loader.Load()
  $hash=Get-LabDigest
  Save-Tree $t
  Assert-Lab ((Get-LabDigest) -ceq $hash) 'Unnecessary renumbering'
  $node=[mRemoteNG.Connection.ConnectionInfo]::new('last-row')
  $node.Name='Append below existing child'
  $node.Hostname='order.invalid'
  (Node $t 'fixture-folder').AddChild($node)
  Save-Tree $t
  $t=$loader.Load()
  $ordered=(Node $t 'fixture-folder').Children[0].ConstantID -ceq 'fixture-child'
  $node=Node $t 'last-row'
  $node.Parent.RemoveChild($node)
  Save-Tree $t
  Exec $c "UPDATE tblCons SET PositionID=IIF(ConstantID='fixture-folder',1,2) WHERE ConstantID IN ('fixture-folder','fixture-child')"
  Assert-Lab $ordered 'Sparse append changed sibling order'
  Result order 'No-op preserved sparse numbering. Append preserved sibling order.'
 }


 if($scenario -eq 'protected'){
  $crypto=[mRemoteNG.Security.SymmetricEncryption.LegacyRijndaelCryptographyProvider]::new()
  $secret=ConvertTo-SecureString -AsPlainText -Force (KeyValue 123)
  $auth=$loader.GetType().GetProperty('AuthenticationRequestor',$flags)
  $q=$c.DbCommand("UPDATE dbo.tblCons SET Password=@a,VNCProxyPassword=@b,RDGatewayPassword=@d WHERE ConstantID='fixture-child'; UPDATE dbo.tblCons SET Password='',VNCProxyPassword='',RDGatewayPassword='' WHERE ConstantID='fixture-folder';UPDATE dbo.tblRoot SET Protected=@p")
  try{
   [void]$q.Parameters.AddWithValue('@p',$crypto.Encrypt('ThisIsProtected',$secret))
   [void]$q.Parameters.AddWithValue('@a',$crypto.Encrypt((KeyValue 1),$secret))
   [void]$q.Parameters.AddWithValue('@b',$crypto.Encrypt((KeyValue 2),$secret))
   [void]$q.Parameters.AddWithValue('@d',$crypto.Encrypt((KeyValue 3),$secret))
   [void]$q.ExecuteNonQuery()
  }finally{$q.Dispose()}
  $bad=ConvertTo-SecureString -AsPlainText -Force (KeyValue 321)
  $auth.SetValue($loader,[Func[mRemoteNG.Tools.Optional[System.Security.SecureString]]]{return ,([mRemoteNG.Tools.Optional[System.Security.SecureString]]::new($bad))})
  $wrongKeyBlocked=$false
  $digest=Get-LabDigest
  try{$wrongKeyBlocked=!(Writable ($loader.Load()))}catch{$wrongKeyBlocked=$_.Exception.GetBaseException().Message -like '*Could not load SQL*'}
  Assert-Lab ($wrongKeyBlocked -and (Get-LabDigest) -ceq $digest) 'Wrong key'
  $auth.SetValue($loader,[Func[mRemoteNG.Tools.Optional[System.Security.SecureString]]]{return ,([mRemoteNG.Tools.Optional[System.Security.SecureString]]::new($secret))})
  $t=$loader.Load()
  Assert-Lab (Writable $t) 'Not writable with correct key'
  Confirm-Passwords (Node $t)
  $rh=RootHash
  $cred=CredHash
  (Node $t).Name='Protected round trip'
  Save-Tree $t
  $t=$loader.Load()
  Confirm-Passwords (Node $t)
  Assert-Lab ((Node $t).Name -ceq 'Protected round trip' -and (RootHash) -ceq $rh -and (CredHash) -ceq $cred) 'Protected data'
  Result protected 'Wrong password refused. Protected edit, reload and byte preservation passed.'
 }

} catch {
 $err=$_.Exception.GetBaseException()
 Write-Host $err.GetType().Name $err.Message
 Write-Host ($err.StackTrace -split "\r?\n" |Select-Object -First 4)
 Write-Host $_.InvocationInfo.ScriptLineNumber
 exit 1
}finally{$c.Dispose()}
