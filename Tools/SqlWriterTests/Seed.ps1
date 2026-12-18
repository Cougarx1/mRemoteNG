# Called only after Run.ps1 has created its new, empty catalog.
# Derive a test layout from the repository's SQL Server DDL. No customer schema is needed.
$src=Get-Content "$PSScriptRoot/../../mRemoteNG/Config/Serializers/ConnectionSerializers/Sql/SqlDatabaseMetaDataRetriever.cs" -Raw
$start=$src.IndexOf('CREATE TABLE [dbo].[tblCons] (')
$end=$src.IndexOf(') ON [PRIMARY]',$start)
if($start -lt 0 -or $end -le $start){throw 'Review updated SQL Server DDL'}
$ddl=$src.Substring($start,$end-$start) -replace '(?m)^.*\[OverrideAliasPort\].*\r?\n',''
$ddl=$ddl -replace '\bvarchar\(', 'nvarchar(' -replace '\btinyint\b','bit'
$ddl=$ddl.TrimEnd().TrimEnd(',')+@"
,
 [DomainName] nvarchar(512) NULL,
 [RowVersion] rowversion NOT NULL
);
CREATE TABLE dbo.tblRoot ([Name] nvarchar(2048) NOT NULL, [Export] bit NOT NULL, [Protected] nvarchar(max) NOT NULL, [ConfVersion] nvarchar(15) NOT NULL);
CREATE TABLE dbo.tblUpdate ([LastUpdate] datetime NULL);
CREATE TABLE dbo.tblExternalTools (ID int PRIMARY KEY);
"@
$c=Conn $db
try {
 if((Scalar $c "SELECT CONVERT(int,SERVERPROPERTY('IsLocalDB'))") -ne 1 -or (Scalar $c 'SELECT DB_NAME()') -cne $db){throw 'Unexpected catalog'}
 Exec $c $ddl
 $root=[mRemoteNG.Tree.Root.RootNodeInfo]::new([mRemoteNG.Tree.Root.RootNodeType]::Connection,'0')
 $root.Name='Synthetic root'
 $folder=[mRemoteNG.Container.ContainerInfo]::new('fixture-folder');$folder.Name='Synthetic folder';$root.AddChild($folder)
 $child=[mRemoteNG.Connection.ConnectionInfo]::new('fixture-child');$child.Name='Synthetic device';$child.Hostname='fixture.invalid';$folder.AddChild($child)
 $meta=[mRemoteNG.Config.Serializers.ConnectionSerializers.Sql.SqlDatabaseMetaDataRetriever]::new()
 $crypto=[mRemoteNG.Security.SymmetricEncryption.LegacyRijndaelCryptographyProvider]::new()
 $cmd=$c.DbCommand("INSERT INTO tblRoot (Name, Export, Protected, ConfVersion) VALUES('Synthetic root',0,@protected,'3.2')")
 [void]$cmd.Parameters.AddWithValue('@protected',$crypto.Encrypt('ThisIsNotProtected',[mRemoteNG.App.Runtime]::EncryptionKey))
 [void]$cmd.ExecuteNonQuery();$cmd.Dispose()
 $provider=[mRemoteNG.Config.DataProviders.SqlDataProvider]::new($c)
 $ser=[mRemoteNG.Config.Serializers.ConnectionSerializers.Sql.DataTableSerializer]::new([mRemoteNG.Security.SaveFilter]::new($false),[mRemoteNG.Security.SymmetricEncryption.LegacyRijndaelCryptographyProvider]::new(),[mRemoteNG.App.Runtime]::EncryptionKey)
 $source=$provider.Load(); $source.Constraints.Clear(); $source.Columns["RowVersion"].AllowDBNull=$true
 $table=$ser.Serialize($root)
 foreach($r in $table.Rows) {
   $row=$source.NewRow()
   foreach($col in $source.Columns){
     $name=$col.ColumnName
     if($name -eq 'ID'){continue}
     if($col.DataType -eq [datetime]){$row[$name]=[datetime]::UtcNow} elseif($table.Columns.Contains($name) -and !$r.IsNull($name)){$row[$name]=$r[$name]}
     elseif($col.DataType -eq [bool]){$row[$name]=$false}
     elseif($col.DataType -eq [int]){$row[$name]=0}
     elseif($col.DataType -eq [string]){$row[$name]=''}
     elseif($col.DataType -eq [datetime]){$row[$name]=[datetime]::UtcNow}
   }
   $source.Rows.Add($row)
 }
 $provider.Save($source)
 Exec $c "UPDATE dbo.tblCons SET DomainName='Sentinel', EnvironmentTags=N'Lab', RDGatewayExternalCredentialProvider=N'Lab', RDGatewayUserViaAPI=N'Lab';"
 if((Scalar $c "SELECT COUNT(*) FROM tblCons") -ne 2){throw 'Synthetic fixture missing hierarchy'}


}finally{$c.Dispose()}
