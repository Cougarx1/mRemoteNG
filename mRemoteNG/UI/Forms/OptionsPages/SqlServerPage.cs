using System;
using mRemoteNG.App;
using mRemoteNG.Config.Connections.Multiuser;
using mRemoteNG.Config.DatabaseConnectors;
using mRemoteNG.Properties;
using mRemoteNG.Security.SymmetricEncryption;
using mRemoteNG.Resources.Language;
using System.Runtime.Versioning;
using mRemoteNG.Config.Settings.Registry;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Linq;

namespace mRemoteNG.UI.Forms.OptionsPages
{
    [SupportedOSPlatform("windows")]
    public sealed partial class SqlServerPage
    {
        #region Private Fields
        private OptRegistrySqlServerPage pageRegSettingsInstance;
        private readonly DatabaseConnectionTester _databaseConnectionTester;
        #endregion

        public SqlServerPage()
        {
            InitializeComponent();
            txtSQLServer.TextChanged += UpdateCertificateTrust;
            foreach (Control input in new Control[] { txtSQLServer, txtSQLDatabaseName, txtSQLUsername, txtSQLPassword, txtSQLAuthType, txtSQLType })
                input.TextChanged += PendingSettingsChanged;
            chkTrustServerCertificate.CheckedChanged += PendingSettingsChanged;
            chkUseSQLServer.CheckedChanged += PendingSettingsChanged;
            txtSQLType.SelectedIndexChanged += UpdateCertificateTrust;
            ApplyTheme();
            PageIcon = Resources.ImageConverter.GetImageAsIcon(Properties.Resources.SQLDatabase_16x);
            _databaseConnectionTester = new DatabaseConnectionTester();
            pageRegSettingsInstance = new OptRegistrySqlServerPage(); // Initialize the field to avoid nullability issues
        }

        public override string PageName
        {
            get => Language.SQLServer.TrimEnd(':');
            set { }
        }

        public override void ApplyLanguage()
        {
            base.ApplyLanguage();

            //lblExperimental.Text = Language.Experimental.ToUpper();
            //lblSQLInfo.Text = Language.SQLInfo;

            chkUseSQLServer.Text = Language.UseSQLServer;
            //lblSQLServer.Text = Language.Hostname;
            lblSQLDatabaseName.Text = Language.Database;
            lblSQLUsername.Text = Language.Username;
            lblSQLPassword.Text = Language.Password;
            lblSQLReadOnly.Text = Language.ReadOnly;
            btnTestConnection.Text = Language.TestConnection;

            lblSectionName.Text = Language.DatabaseConnectionManager;
            tabPage1.Text = Language.ServerAndCredentials;
            lblSQLAuthType.Text = Language.SqlAuthentication;
            lblSQLType.Text = Language.DatabasePlatform;
            tabPage2.Text = Language.ConnectionProperties;
            mrngLabel19.Text = Language.NetworkPacketSize;
            mrngLabel18.Text = Language.NetworkProtocol;
            mrngLabel1.Text = Language.ConnectionTimeoutSeconds;
            mrngLabel9.Text = Language.ExecutionTimeoutSeconds;
            tabPage3.Text = Language.TabSecurity;
            mrngLabel7.Text = Language.TrustServerCertificate;
            mrngLabel3.Text = Language.HostNameInCertificate;
            mrngLabel11.Text = Language.ProtocolLabel;
            mrngLabel12.Text = Language.EncryptionLabel;
            mrngLabel13.Text = Language.EnableAlwaysEncrypted;
            mrngLabel14.Text = Language.EnableSecureEnclaves;
            mrngLabel15.Text = Language.EnclaveAttestation;
            mrngLabel16.Text = Language.UrlLabel;
            mrngLabel17.Text = Language.EnableMARS;
            tabPage4.Text = Language.TabSetup;
            DCMSetupRdBtnC.Text = Language.CreateTableStructure;
            DCMSetupRdBtnV.Text = Language.VerifyTableStructure;
            DCMSetuplblschema.Text = Language.ChooseSchema;
            DCMSetuplbladminuser.Text = Language.DbAdminUser;
            DCMSetuplbluserpwd.Text = Language.DbUserPassword;
            DCMSetuplbluser.Text = Language.DbUser;
            DCMSetuplbldbname.Text = Language.DatabaseName;
            DCMSetuplbladminpwd.Text = Language.DbAdminPassword;
            btnExpandOptions.Text = Language.AdvancedExpand;
            mrngLabel4.Text = Language.ServerNameOrIp;
            mrngLabel5.Text = Language.DatabaseName;
            mrngLabel6.Text = Language.UsernameLabel;

            lblRegistrySettingsUsedInfo.Text = Language.OptionsCompanyPolicyMessage;
        }

        public override void LoadSettings()
        {
            chkUseSQLServer.Checked = Properties.OptionsDBsPage.Default.UseSQLServer;
            txtSQLType.SelectedIndex = Properties.OptionsDBsPage.Default.SQLServerType.StartsWith("mysql", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            txtSQLServer.Text = Properties.OptionsDBsPage.Default.SQLHost;
            txtSQLDatabaseName.Text = DatabaseNameOrDefault(Properties.OptionsDBsPage.Default.SQLDatabaseName);
            string user = Properties.OptionsDBsPage.Default.SQLUser;
            txtSQLAuthType.SelectedIndex = string.IsNullOrEmpty(user) && txtSQLType.SelectedIndex == 0 ? 0 : 1;
            if (txtSQLAuthType.SelectedIndex == 1)
                txtSQLUsername.Text = user;
            txtSQLPassword.Text = txtSQLAuthType.SelectedIndex == 0 ? "" : SqlLoginSecret.Read(Properties.OptionsDBsPage.Default.SQLPass);
            UpdateCertificateTrust(this, EventArgs.Empty);
            chkSQLReadOnly.Checked = Properties.OptionsDBsPage.Default.SQLReadOnly;
            PendingSettingsChanged(this, EventArgs.Empty);
        }

        private int _settingsRevision;

        internal static string DatabaseNameOrDefault(string? name) =>
            string.IsNullOrWhiteSpace(name) ? "mRemoteNG" : name;

        private void PendingSettingsChanged(object? sender, EventArgs e)
        {
            _settingsRevision++;
            // The simple view is a read-only summary of the same pending values.
            mrngTextBox2.Text = txtSQLServer.Text;
            mrngTextBox1.Text = DatabaseNameOrDefault(txtSQLDatabaseName.Text);
            mrngTextBox4.Text = txtSQLUsername.Text;
            lblTestConnectionResults.Text = "";
            imgConnectionStatus.Image = null;
        }

        private string DatabaseType => txtSQLType.SelectedIndex == 1 ? "mysql" : "mssql";

        private void UpdateCertificateTrust(object? sender, EventArgs e)
        {
            chkTrustServerCertificate.Enabled = DatabaseType == "mssql";
            chkTrustServerCertificate.Checked = chkTrustServerCertificate.Enabled &&
                DatabaseConnectorFactory.IsCertificateTrustedFor(txtSQLServer.Text);
        }

        internal (string Username, string Password) SelectedCredentials()
        {
            if (DatabaseType == "mssql" && txtSQLAuthType.SelectedIndex == 0)
                return ("", "");
            if (txtSQLAuthType.SelectedIndex != 1)
                throw new InvalidOperationException("Select a supported database authentication method.");
            if (string.IsNullOrWhiteSpace(txtSQLUsername.Text))
                throw new InvalidOperationException("Enter a login name for SQL authentication.");
            return (txtSQLUsername.Text, txtSQLPassword.Text);
        }

        public override void SaveSettings()
        {
            base.SaveSettings();
            ApplyDatabaseSettings();
        }

        internal void ApplyDatabaseSettings()
        {
            var settings = Properties.OptionsDBsPage.Default;
            bool wasEnabled = settings.UseSQLServer;
            if ((wasEnabled || chkUseSQLServer.Checked) && Runtime.ConnectionsService.HasUnsavedChanges)
                throw new InvalidOperationException("Save or export pending edits before changing the connection source.");
            if (!chkUseSQLServer.Checked)
            {
                settings.UseSQLServer = false;
                if (wasEnabled) DisableSql();
                return;
            }
            // Keep the old destination and credentials paired with the old tree
            // until the replacement database has been loaded successfully.
            var previous = (settings.SQLServerType, settings.SQLHost, settings.SQLDatabaseName,
                settings.SQLUser, settings.SQLPass, settings.SQLReadOnly, settings.SQLTrustedCertificateHost, settings.SQLWriterApproval);
            try
            {
                Runtime.ConnectionsService.PauseDatabaseWrites();
                var credentials = SelectedCredentials();
                settings.UseSQLServer = true;
                settings.SQLServerType = DatabaseType;
                settings.SQLHost = txtSQLServer.Text;
                settings.SQLDatabaseName = DatabaseNameOrDefault(txtSQLDatabaseName.Text);
                settings.SQLUser = credentials.Username;
                settings.SQLPass = SqlLoginSecret.Write(credentials.Password);
                settings.SQLReadOnly = chkSQLReadOnly.Checked;
                settings.SQLTrustedCertificateHost = DatabaseType == "mssql" && chkTrustServerCertificate.Checked
                    ? txtSQLServer.Text : string.Empty;
                if (settings.SQLReadOnly) settings.SQLWriterApproval = string.Empty;
                ReinitializeSqlUpdater();
                Runtime.ConnectionsService.ResumeDatabaseWrites();
            }
            catch (Exception ex)
            {
                settings.UseSQLServer = wasEnabled;
                (settings.SQLServerType, settings.SQLHost, settings.SQLDatabaseName,
                    settings.SQLUser, settings.SQLPass, settings.SQLReadOnly, settings.SQLTrustedCertificateHost, settings.SQLWriterApproval) = previous;
                throw new InvalidOperationException(Language.LoadFromSqlFailed + Environment.NewLine + ex.Message, ex);
            }
        }

        public override void LoadRegistrySettings()
        {
            Type settingsType = typeof(OptRegistrySqlServerPage);
            RegistryLoader.RegistrySettings.TryGetValue(settingsType, out var settings);

            // Ensure settings is not null before assignment
            if (settings is OptRegistrySqlServerPage registrySettings)
            {
                pageRegSettingsInstance = registrySettings;
            }
            else
            {
                pageRegSettingsInstance = new OptRegistrySqlServerPage(); // Initialize with a new instance instead of null
                return; // Exit early if settings is null
            }

            RegistryLoader.Cleanup(settingsType);

            // Skip validation of SQL Server registry settings if not set in the registry.
            if (!pageRegSettingsInstance.UseSQLServer.IsSet)
                return;

            // Updates the visibility of the information label indicating whether registry settings are used.
            lblRegistrySettingsUsedInfo.Visible = true;
            DisableControl(chkUseSQLServer);

            // End validation of SQL Server registry settings if UseSQLServer is false.
            if (!Properties.OptionsDBsPage.Default.UseSQLServer)
                return;

            // ***
            // Disable controls based on the registry settings.
            //
            if (pageRegSettingsInstance.SQLServerType.IsSet)
                DisableControl(txtSQLType);

            if (pageRegSettingsInstance.SQLHost.IsSet)
                DisableControl(txtSQLServer);

            if (pageRegSettingsInstance.SQLDatabaseName.IsSet)
                DisableControl(txtSQLDatabaseName);

            if (pageRegSettingsInstance.SQLUser.IsSet)
            {
                DisableControl(txtSQLUsername);
                DisableControl(txtSQLAuthType);
            }

            if (pageRegSettingsInstance.SQLPassword.IsSet)
                DisableControl(txtSQLPassword);

            if (pageRegSettingsInstance.SQLReadOnly.IsSet)
                DisableControl(chkSQLReadOnly);
        }

        private void ReinitializeSqlUpdater()
        {
            Runtime.ConnectionsService.RemoteConnectionsSyncronizer?.Dispose();
            Runtime.ConnectionsService.RemoteConnectionsSyncronizer = null!;
            var next = new RemoteConnectionsSyncronizer(new SqlConnectionsUpdateChecker());
            try
            {
                if (!Runtime.ConnectionsService.ReloadSqlIfClean(() => true))
                    throw new InvalidOperationException("The tree changed during Apply. Review pending edits and try again.");
                SqlWriterActivation.Offer(this);
                Runtime.ConnectionsService.RemoteConnectionsSyncronizer = next;
                next.Enable();
            }
            catch
            {
                Runtime.ConnectionsService.RemoteConnectionsSyncronizer = null!;
                next.Dispose();
                throw;
            }
        }

        private void DisableSql()
        {
            Runtime.ConnectionsService.RemoteConnectionsSyncronizer?.Dispose();
            Runtime.ConnectionsService.RemoteConnectionsSyncronizer = null!;
            Runtime.LoadConnections(true);
        }

        private void chkUseSQLServer_CheckedChanged(object sender, EventArgs e)
        {
            toggleSQLPageControls(chkUseSQLServer.Checked);
        }

        /// <summary>
        /// Enable or disable SQL connection page controls based on SQL server settings availability.
        /// Controls are enabled if corresponding registry settings are not set, allowing user interaction
        /// when SQL server usage is enabled.
        /// </summary>
        /// <param name="useSQLServer">Flag indicating whether SQL server functionality is enabled.</param>
        private void toggleSQLPageControls(bool useSQLServer)
        {
            if (!chkUseSQLServer.Enabled) return;
            pnlServerBlock.Visible = useSQLServer;
        }

        private void btnExpandOptions_Click(object sender, EventArgs e)
        {
            if (!tabCtrlSQL.Visible)
            {
                btnExpandOptions.Text = "<< Simple";
                tabCtrlSQL.Visible = true;
            }
            else
            {
                btnExpandOptions.Text = Language.AdvancedExpand;
                tabCtrlSQL.Visible = false;
            }
        }

        private async void btnTestConnection_Click(object sender, EventArgs e)
        {
            if (string.IsNullOrWhiteSpace(txtSQLServer.Text))
            {
                UpdateConnectionImage(false);
                lblTestConnectionResults.Text = "Enter a server name under Advanced.";
                return;
            }

            txtSQLDatabaseName.Text = DatabaseNameOrDefault(txtSQLDatabaseName.Text);
            string username, password;
            try { (username, password) = SelectedCredentials(); }
            catch (InvalidOperationException ex)
            {
                UpdateConnectionImage(false);
                lblTestConnectionResults.Text = ex.Message;
                return;
            }

            int revision = _settingsRevision;
            lblTestConnectionResults.Text = Language.TestingConnection;
            imgConnectionStatus.Image = Properties.Resources.Loading_Spinner;
            btnTestConnection.Enabled = false;
            try
            {
                // Open just the requested catalog. Do not change the active source or settings.
                var result = await _databaseConnectionTester.TestConnectivity(DatabaseType, txtSQLServer.Text,
                    txtSQLDatabaseName.Text, username, password, chkTrustServerCertificate.Checked);
                if (IsDisposed || Disposing || revision != _settingsRevision) return;
                UpdateConnectionImage(result == ConnectionTestResult.ConnectionSucceded);
                lblTestConnectionResults.Text = result switch
                {
                    ConnectionTestResult.ConnectionSucceded => Language.ConnectionSuccessful,
                    ConnectionTestResult.ServerNotAccessible => string.Format(Language.ServerNotAccessible, txtSQLServer.Text),
                    ConnectionTestResult.CredentialsRejected => "Login failed. Check the account and authentication method.",
                    ConnectionTestResult.UnknownDatabase => string.Format(Language.DatabaseNotAvailable, txtSQLDatabaseName.Text),
                    _ => "Connection failed. Check server, certificate and database settings."
                };
            }
            finally
            {
                if (!IsDisposed && !Disposing) btnTestConnection.Enabled = true;
            }
        }

        private void UpdateConnectionImage(bool connectionSuccess)
        {
            imgConnectionStatus.Image = connectionSuccess ? Properties.Resources.Test_16x : Properties.Resources.LogError_16x;
        }

        private void txtSQLAuthType_SelectedIndexChanged(object sender, EventArgs e)
        {
            // Ensure SelectedItem is not null before accessing it
            if (txtSQLAuthType.SelectedItem != null)
            {
                // Get the selected value
                string? selectedValue = txtSQLAuthType.SelectedItem.ToString();

                // Check the selected value and call appropriate action
                if (selectedValue == "Windows Authentication")
                {
                    lblSQLUsername.Text = "User name:";
                    lblSQLUsername.Enabled = false;
                    txtSQLUsername.Enabled = false;
                    txtSQLUsername.Text = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
                    txtSQLPassword.Clear();
                    lblSQLPassword.Visible = false;
                    txtSQLPassword.Visible = false;
                }
                else if (selectedValue == "SQL Server Authentication")
                {
                    lblSQLUsername.Text = "login:";
                    lblSQLUsername.Enabled = true;
                    txtSQLUsername.Enabled = true;
                    txtSQLUsername.Text = "";
                    lblSQLPassword.Visible = true;
                    txtSQLPassword.Visible = true;
                }
                else if (selectedValue == "Microsoft Entra MFA")
                {
                    lblSQLUsername.Text = "User name:";
                    lblSQLUsername.Enabled = true;
                    txtSQLUsername.Enabled = true;
                    txtSQLUsername.Text = "";
                    lblSQLPassword.Visible = false;
                    txtSQLPassword.Visible = false;
                }
                else if (selectedValue == "Microsoft Entra Password")
                {
                    lblSQLUsername.Text = "User name:";
                    lblSQLUsername.Enabled = true;
                    txtSQLUsername.Enabled = true;
                    txtSQLUsername.Text = "";
                    lblSQLPassword.Visible = true;
                    txtSQLPassword.Visible = true;
                }
                else if (selectedValue == "Microsoft Entra Integrated")
                {
                    lblSQLUsername.Text = "User name:";
                    lblSQLUsername.Enabled = false;
                    txtSQLUsername.Enabled = false;
                    txtSQLUsername.Text = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
                    lblSQLPassword.Visible = false;
                    txtSQLPassword.Visible = false;
                }
                else if (selectedValue == "Microsoft Entra Service Principal")
                {
                    lblSQLUsername.Text = "User name:";
                    lblSQLUsername.Enabled = true;
                    txtSQLUsername.Enabled = true;
                    txtSQLUsername.Text = "";
                    lblSQLPassword.Visible = true;
                    txtSQLPassword.Visible = true;
                }
                else if (selectedValue == "Microsoft Entra Managed Identity")
                {
                    lblSQLUsername.Text = "User assigned identity:";
                    lblSQLUsername.Enabled = true;
                    txtSQLUsername.Enabled = true;
                    txtSQLUsername.Text = "";
                    lblSQLPassword.Visible = false;
                    txtSQLPassword.Visible = false;
                }
                else if (selectedValue == "Microsoft Entra Default")
                {
                    lblSQLUsername.Text = "User name:";
                    lblSQLUsername.Enabled = true;
                    txtSQLUsername.Enabled = true;
                    txtSQLUsername.Text = "";
                    lblSQLPassword.Visible = false;
                    txtSQLPassword.Visible = false;
                }
                else
                {
                    // Handle other values or do nothing
                    Console.WriteLine("No matching option.");
                }
            }
        }

        private void DCMSetupRdBtnV_CheckedChanged(object sender, EventArgs e)
        {
            if (DCMSetupRdBtnV.Checked)
            {
                DCMSetuplbluser.Visible = false;
                DCMSetuptxtuser.Visible = false;
                DCMSetuplbluserpwd.Visible = false;
                DCMSetuptxtuserpwd.Visible = false;
            }
        }

        private void DCMSetupRdBtnC_CheckedChanged(object sender, EventArgs e)
        {
            if (DCMSetupRdBtnC.Checked)
            {
                DCMSetuplbluser.Visible = true;
                DCMSetuptxtuser.Visible = true;
                DCMSetuplbluserpwd.Visible = true;
                DCMSetuptxtuserpwd.Visible = true;
            }
        }

        private void SqlServerPage_Load(object sender, EventArgs e)
        {
            // Initial load
            RefreshSchemaFiles();

            // Attach the DropDown event handler
            DCMSetupddschema.DropDown += DCMSetupddschema_DropDown;
        }

        private void DCMSetupddschema_DropDown(object? sender, EventArgs e)
        {
            // Refresh files each time dropdown is opened
            RefreshSchemaFiles();
        }

        private void RefreshSchemaFiles()
        {
            try
            {
                // Store the currently selected item
                string? currentSelection = DCMSetupddschema.SelectedValue?.ToString();

                // Get the application's running directory
                string schemasFolder = Path.Combine(Application.StartupPath, "Schemas");

                // Check if Schemas folder exists
                if (!Directory.Exists(schemasFolder))
                {
                    DCMSetupddschema.DataSource = null;
                    DCMSetupddschema.Items.Clear();
                    DCMSetupddschema.Items.Add("Schemas folder not found");
                    return;
                }

                // Get all files matching the pattern
                var schemaFiles = Directory.GetFiles(schemasFolder, "mremoteng_confcons_*.xsd");

                if (schemaFiles.Length == 0)
                {
                    DCMSetupddschema.DataSource = null;
                    DCMSetupddschema.Items.Clear();
                    DCMSetupddschema.Items.Add("No schema files found");
                    return;
                }

                // Extract version numbers and sort
                var filesWithVersions = schemaFiles
                    .Select(file => new
                    {
                        FilePath = file,
                        FileName = Path.GetFileName(file),
                        Version = ExtractVersionNumber(file)
                    })
                    .OrderByDescending(x => x.Version)
                    .ToList();

                // Add files to ComboBox
                DCMSetupddschema.DataSource = filesWithVersions;
                DCMSetupddschema.DisplayMember = "FileName";
                DCMSetupddschema.ValueMember = "FilePath";

                // Try to restore the previous selection if it still exists
                if (!string.IsNullOrEmpty(currentSelection))
                {
                    var itemToSelect = filesWithVersions.FirstOrDefault(x => x.FilePath == currentSelection);
                    if (itemToSelect != null)
                    {
                        DCMSetupddschema.SelectedValue = itemToSelect.FilePath;
                    }
                    else if (filesWithVersions.Count > 0)
                    {
                        // Select the highest version if previous selection no longer exists
                        DCMSetupddschema.SelectedIndex = 0;
                    }
                }
                else if (filesWithVersions.Count > 0)
                {
                    // Select the highest version if there was no previous selection
                    DCMSetupddschema.SelectedIndex = 0;
                }
            }
            catch (Exception ex)
            {
                DCMSetupddschema.DataSource = null;
                DCMSetupddschema.Items.Clear();
                DCMSetupddschema.Items.Add($"Error: {ex.Message}");
            }
        }

        private Version ExtractVersionNumber(string filePath)
        {
            string fileName = Path.GetFileNameWithoutExtension(filePath);
            var match = Regex.Match(fileName, @"mremoteng_confcons_v(\d+)_(\d+)");

            if (match.Success && match.Groups.Count == 3)
            {
                int major = int.Parse(match.Groups[1].Value);
                int minor = int.Parse(match.Groups[2].Value);
                return new Version(major, minor);
            }

            return new Version(0, 0);
        }
    }
}
