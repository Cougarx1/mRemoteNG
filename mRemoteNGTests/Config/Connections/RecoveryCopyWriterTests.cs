using System;
using System.IO;
using mRemoteNG.Config.Connections;
using NUnit.Framework;

namespace mRemoteNGTests.Config.Connections;

public class RecoveryCopyWriterTests
{
    [Test]
    public void ExistingDestinationIsNeverReplaced()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"mremote-recovery-{Guid.NewGuid():N}");
        string destination = Path.Combine(directory, "connections.xml");
        Directory.CreateDirectory(directory);
        File.WriteAllText(destination, "original");
        try
        {
            Assert.That(() => RecoveryCopyWriter.WriteNew(destination,
                temporary => File.WriteAllText(temporary, "replacement")),
                Throws.InstanceOf<IOException>());
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(destination), Is.EqualTo("original"));
                Assert.That(Directory.GetFiles(directory, "*.recovery-tmp"), Is.Empty);
            });
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public void NewDestinationIsPublishedAndCannotBeReused()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"mremote-recovery-{Guid.NewGuid():N}");
        string destination = Path.Combine(directory, "connections.xml");
        Directory.CreateDirectory(directory);
        try
        {
            RecoveryCopyWriter.WriteNew(destination,
                temporary => File.WriteAllText(temporary, "recovery"));
            Assert.That(File.ReadAllText(destination), Is.EqualTo("recovery"));
            Assert.That(() => RecoveryCopyWriter.WriteNew(destination,
                temporary => File.WriteAllText(temporary, "replacement")),
                Throws.InstanceOf<IOException>());
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(destination), Is.EqualTo("recovery"));
                Assert.That(Directory.GetFiles(directory, "*.recovery-tmp"), Is.Empty);
            });
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
