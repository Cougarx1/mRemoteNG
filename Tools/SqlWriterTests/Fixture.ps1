param([string]$bin,[string]$db)
$ErrorActionPreference='Stop'
if($db -notmatch '^PathBCompat_[a-f0-9]{32}$'){throw 'Expected a private fixture name'}
if($env:MRNG_TEST_LOCALDB -notmatch '^[a-z0-9_-]{1,64}$'){throw 'Expected local instance name'}
$server='(localdb)\'+$env:MRNG_TEST_LOCALDB
$lib=if(Test-Path "$bin/Assemblies/Microsoft.Data.SqlClient.dll"){Join-Path $bin 'Assemblies'}else{$bin}
Add-Type -TypeDefinition 'using System; using System.IO; using System.Runtime.Loader; public static class FixtureResolver { public static void Use(string dir) { AssemblyLoadContext.Default.Resolving += (ctx,n) => { var f=Path.Combine(dir,n.Name+".dll");return File.Exists(f)?ctx.LoadFromAssemblyPath(f):null;};}}'
[FixtureResolver]::Use($lib)
foreach($name in 'Microsoft.Data.SqlClient.Extensions.Abstractions','Microsoft.Data.SqlClient.Internal.Logging','Microsoft.Data.SqlClient','ObjectListView','log4net','BouncyCastle.Cryptography','MySql.Data'){if(Test-Path "$lib/$name.dll"){[void][Reflection.Assembly]::LoadFrom("$lib/$name.dll")}}
$app=[Reflection.Assembly]::LoadFrom("$bin/mRemoteNG.dll")
function Conn($catalog){$v=[mRemoteNG.Config.DatabaseConnectors.MSSqlDatabaseConnector]::new($server,$catalog,'','');$v.Connect();return $v}
function Exec($c,$sql){$q=$c.DbCommand($sql);try{[void]$q.ExecuteNonQuery()}finally{$q.Dispose()}}
function Scalar($c,$sql){$q=$c.DbCommand($sql);try{$q.ExecuteScalar()}finally{$q.Dispose()}}
