using System.Data;
using mRemoteNG.Config.Connections;
using mRemoteNG.Connection;
using mRemoteNG.Container;
using mRemoteNG.Tree.Root;
using NUnit.Framework;

namespace mRemoteNGTests;

public class SqlRowVersionStoreTests
{
    [TestCase(1205, "deadlock")]
    [TestCase(-2, "uncertain")]
    [TestCase(1222, "uncertain")]
    [TestCase(229, "permission")]
    [TestCase(2628, "column size")]
    public void SqlFailuresGiveDistinctRecoveryAdvice(int number, string expected) =>
        Assert.That(SqlWriterException.SaveReason(number), Does.Contain(expected));

    [Test]
    public void AuthenticationErrorsKeepExistingHandling() =>
        Assert.That(SqlWriterException.SaveReason(18456), Is.Null);

    [Test]
    public void CaptureDoesNotEchoRawData()
    {
        Assert.That(SqlWriterException.ViewReason(new DataException("marker")), Does.Not.Contain("marker"));
        Assert.That(SqlWriterException.ViewReason(new SqlWriterException("binding mismatch")), Is.EqualTo("binding mismatch"));
        Assert.That(SqlWriterException.ViewReason(new DBConcurrencyException()), Does.Contain("Reload"));
    }

    [Test]
    public void ConversionLossIsNotAStaleEdit()
    {
        var error = Assert.Throws<SqlWriterException>(() => SqlRowVersionStore.VerifyStoredValue("?", "漢"));
        Assert.That(error!.Message, Does.Contain("encoding").And.Not.Contain("漢"));
        SqlRowVersionStore.VerifyStoredValue("漢", "漢");
    }

    private static DataTable Rows()
    {
        DataTable rows = new();
        rows.Columns.Add("ConstantID");
        rows.Columns.Add("ParentID");
        rows.Columns.Add("Type");
        rows.Columns.Add("PositionID", typeof(int));
        rows.Rows.Add("a", "0", "Container", 1);
        rows.Rows.Add("b", "a", "Connection", 2);
        return rows;
    }

    [Test]
    public void ValidHierarchyIsAccepted()
    {
        SqlRowVersionStore.ValidateTree(Rows());
        SqlRowVersionStore.ValidateTree(Rows().Clone());
    }

    [TestCase("c", "b", "Connection", 3)]
    [TestCase("c", "missing", "Connection", 3)]
    [TestCase("c", "c", "Container", 3)]
    [TestCase("c", "a", "Unexpected", 3)]
    [TestCase("0", "a", "Connection", 3)]
    [TestCase("A", "0", "Container", 3)]
    [TestCase("c", "a", "Connection", 2)]
    [TestCase("c", "A", "Connection", 3)]
    public void AmbiguousRowsAreRejected(string id, string parent, string type, int order)
    {
        var rows = Rows();
        rows.Rows.Add(id, parent, type, order);
        Assert.Throws<DataException>(() => SqlRowVersionStore.ValidateTree(rows));
    }

    [Test]
    public void CycleIsRejected()
    {
        var rows = Rows();
        rows.Rows.Add("c", "a", "Container", 3);
        rows.Rows[0]["ParentID"] = "c";
        Assert.Throws<DataException>(() => SqlRowVersionStore.ValidateTree(rows));
    }

    [Test]
    public void SparseNumbersAreAllowedButReversingSiblingsIsDetected()
    {
        var rows = Rows();
        rows.Rows.Add("c", "a", "Connection", 3);
        var sparse = rows.Copy();
        sparse.Rows[1]["PositionID"] = 20;
        sparse.Rows[2]["PositionID"] = 30;
        Assert.That(SqlRowVersionStore.SameTreeOrder(rows, sparse), Is.True);
        sparse.Rows[2]["PositionID"] = 3;
        Assert.That(SqlRowVersionStore.SameTreeOrder(rows, sparse), Is.False);
    }

    [Test]
    public void CompareTokenContents()
    {
        Assert.That(SqlRowVersionStore.SameValue(new byte[] { 1, 3 }, new byte[] { 1, 3 }), Is.True);
        Assert.That(SqlRowVersionStore.SameValue(new byte[] { 1, 3 }, new byte[] { 1, 4 }), Is.False);
    }

    [Test]
    public void ProjectionDoesNotCopyParentSecretIntoChild()
    {
        var root = new RootNodeInfo(RootNodeType.Connection, "0");
        var folder = new ContainerInfo("a") { Password = "parent" };
        var child = new ConnectionInfo("b") { Password = "child" };
        root.AddChild(folder);
        folder.AddChild(child);
        child.Inheritance.Password = true;
        Assert.That(child.Password, Is.EqualTo("parent"));
        Assert.That(child.LocalValuesForSerialization().Password, Is.EqualTo("child"));
        Assert.That(child.Parent, Is.SameAs(folder));
        Assert.That(child.Password, Is.EqualTo("parent"));
    }
}
