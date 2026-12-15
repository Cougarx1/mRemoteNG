using System.IO;
using mRemoteNG.Tools;
using NUnit.Framework;

namespace mRemoteNGTests.Tools;

public class PuttyTypeDetectorTests
{
    [Test]
    public void FileWithoutVersionResources_IsUnknown()
    {
        var path = Path.GetTempFileName();
        try
        {
            Assert.That(PuttyTypeDetector.GetPuttyType(path), Is.EqualTo(PuttyTypeDetector.PuttyType.Unknown));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
