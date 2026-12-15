using System;
using System.Diagnostics;
using System.Reflection;
using mRemoteNG.Connection;
using mRemoteNG.Tools;
using NUnit.Framework;

namespace mRemoteNGTests.Tools
{
    [TestFixture]
    public class ExternalToolTests
    {
        [Test]
        public void PasswordWithEqualsSignIsPassedCorrectly()
        {
            // Arrange
            var connectionInfo = new ConnectionInfo
            {
                Password = "Z-3=Wv99/Aq",
                Hostname = "testhost",
                Username = "testuser"
            };

            var externalTool = new ExternalTool
            {
                DisplayName = "Test Tool",
                FileName = "test.exe",
                Arguments = "-u %USERNAME% -p %PASSWORD% -h %HOSTNAME%"
            };

            // Act
            var process = new Process();
            var setProcessPropertiesMethod = typeof(ExternalTool).GetMethod(
                "SetProcessProperties",
                BindingFlags.NonPublic | BindingFlags.Instance
            );
            setProcessPropertiesMethod!.Invoke(externalTool, new object[] { process, connectionInfo });

            // Assert
            Assert.That(process.StartInfo.ArgumentList,
                Is.EqualTo(new[] { "-u", "testuser", "-p", "Z-3=Wv99/Aq", "-h", "testhost" }));
        }

        [Test]
        public void PasswordWithSpecialCharactersIsPassedCorrectly()
        {
            // Arrange
            var connectionInfo = new ConnectionInfo
            {
                Password = "P@ss=W0rd!",
                Hostname = "testhost",
                Username = "testuser"
            };

            var externalTool = new ExternalTool
            {
                DisplayName = "Test Tool",
                FileName = "test.exe",
                Arguments = "-p %PASSWORD%"
            };

            // Act
            var process = new Process();
            var setProcessPropertiesMethod = typeof(ExternalTool).GetMethod(
                "SetProcessProperties",
                BindingFlags.NonPublic | BindingFlags.Instance
            );
            setProcessPropertiesMethod!.Invoke(externalTool, new object[] { process, connectionInfo });

            // Assert
            Assert.That(process.StartInfo.ArgumentList,
                Is.EqualTo(new[] { "-p", "P@ss=W0rd!" }));
        }

        [Test]
        public void MultipleArgumentsAreParsedCorrectly()
        {
            // Arrange
            var connectionInfo = new ConnectionInfo
            {
                Password = "TestPass=123",
                Hostname = "myhost.com",
                Username = "admin",
                Port = 8080
            };

            var externalTool = new ExternalTool
            {
                DisplayName = "Test Tool",
                FileName = "app.exe",
                Arguments = "--host %HOSTNAME% --port %PORT% --user %USERNAME% --pass %PASSWORD%"
            };

            // Act
            var process = new Process();
            var setProcessPropertiesMethod = typeof(ExternalTool).GetMethod(
                "SetProcessProperties",
                BindingFlags.NonPublic | BindingFlags.Instance
            );
            setProcessPropertiesMethod!.Invoke(externalTool, new object[] { process, connectionInfo });

            // Assert
            Assert.That(process.StartInfo.ArgumentList,
                Is.EqualTo(new[] { "--host", "myhost.com", "--port", "8080", "--user", "admin", "--pass", "TestPass=123" }));
        }

        [Test]
        public void ArgumentsWithSpaces_AreParsedCorrectly()
        {
            // Arrange
            var connectionInfo = new ConnectionInfo
            {
                Hostname = "test host",
                Username = "user name"
            };

            var externalTool = new ExternalTool
            {
                DisplayName = "Test Tool",
                FileName = "app.exe",
                Arguments = "--host \"%HOSTNAME%\" --user \"%USERNAME%\""
            };

            // Act
            var process = new Process();
            var setProcessPropertiesMethod = typeof(ExternalTool).GetMethod(
                "SetProcessProperties",
                BindingFlags.NonPublic | BindingFlags.Instance
            );
            setProcessPropertiesMethod!.Invoke(externalTool, new object[] { process, connectionInfo });

            // Assert - When not elevated, arguments should be in ArgumentList
            if (!externalTool.RunElevated)
            {
                Assert.That(process.StartInfo.ArgumentList.Count, Is.GreaterThan(0));
                // Arguments with spaces should be preserved in ArgumentList
                Assert.That(process.StartInfo.ArgumentList, Is.EqualTo(new[] { "--host", "test host", "--user", "user name" }));
            }
        }

        [TestCase("two words")]
        [TestCase("a\" --other-argument injected")]
        [TestCase(@"C:\folder\with spaces\")]
        [TestCase("%!^<>&|()")]
        public void ReplacementIsPassedAsOneLiteralArgument(string password)
        {
            var connection = new ConnectionInfo { Password = password };
            var tool = new ExternalTool { FileName = "test.exe", Arguments = "--password %PASSWORD% --end" };
            using var process = new Process();
            typeof(ExternalTool).GetMethod("SetProcessProperties", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(tool, new object[] { process, connection });
            Assert.That(process.StartInfo.ArgumentList, Is.EqualTo(new[] { "--password", password, "--end" }));
            Assert.That(process.StartInfo.Arguments, Is.Empty);
        }

        [Test]
        public void ValidExecutablePath_DoesNotThrow()
        {
            // Arrange
            var connectionInfo = new ConnectionInfo();
            var externalTool = new ExternalTool
            {
                DisplayName = "Test Tool",
                FileName = "notepad.exe",
                Arguments = ""
            };

            // Act & Assert
            var process = new Process();
            var setProcessPropertiesMethod = typeof(ExternalTool).GetMethod(
                "SetProcessProperties",
                BindingFlags.NonPublic | BindingFlags.Instance
            );
            
            Assert.DoesNotThrow(() => setProcessPropertiesMethod!.Invoke(externalTool, new object[] { process, connectionInfo }));
        }

        [Test]
        public void InvalidExecutablePath_ThrowsArgumentException()
        {
            // Arrange
            var connectionInfo = new ConnectionInfo();
            var externalTool = new ExternalTool
            {
                DisplayName = "Test Tool",
                FileName = "notepad.exe & calc.exe", // Command injection attempt
                Arguments = ""
            };

            // Act & Assert
            var process = new Process();
            var setProcessPropertiesMethod = typeof(ExternalTool).GetMethod(
                "SetProcessProperties",
                BindingFlags.NonPublic | BindingFlags.Instance
            );

            var ex = Assert.Throws<TargetInvocationException>(() => 
                setProcessPropertiesMethod!.Invoke(externalTool, new object[] { process, connectionInfo }));
            Assert.That(ex.InnerException, Is.TypeOf<ArgumentException>());
        }

        [Test]
        public void RunElevated_UsesShellExecuteTrue()
        {
            // Arrange
            var connectionInfo = new ConnectionInfo();
            var externalTool = new ExternalTool
            {
                DisplayName = "Test Tool",
                FileName = "notepad.exe",
                Arguments = "--test",
                RunElevated = true
            };

            // Act
            var process = new Process();
            var setProcessPropertiesMethod = typeof(ExternalTool).GetMethod(
                "SetProcessProperties",
                BindingFlags.NonPublic | BindingFlags.Instance
            );
            setProcessPropertiesMethod!.Invoke(externalTool, new object[] { process, connectionInfo });

            // Assert
            Assert.That(process.StartInfo.UseShellExecute, Is.True);
            Assert.That(process.StartInfo.Verb, Is.EqualTo("runas"));
        }

        [Test]
        public void RunNotElevated_UsesShellExecuteFalse()
        {
            // Arrange
            var connectionInfo = new ConnectionInfo();
            var externalTool = new ExternalTool
            {
                DisplayName = "Test Tool",
                FileName = "notepad.exe",
                Arguments = "--test",
                RunElevated = false
            };

            // Act
            var process = new Process();
            var setProcessPropertiesMethod = typeof(ExternalTool).GetMethod(
                "SetProcessProperties",
                BindingFlags.NonPublic | BindingFlags.Instance
            );
            setProcessPropertiesMethod!.Invoke(externalTool, new object[] { process, connectionInfo });

            // Assert
            Assert.That(process.StartInfo.UseShellExecute, Is.False);
        }
    }
}
