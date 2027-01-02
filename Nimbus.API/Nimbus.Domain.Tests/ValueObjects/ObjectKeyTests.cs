using Nimbus.Domain.Exceptions;
using Nimbus.Domain.ValueObjects;
namespace Nimbus.Domain.Tests.ValueObjects;

/// <summary>Issue #58: cache entries drawn from one owner's data live under that owner's prefix.</summary>
[TestFixture]
public class ObjectKeyTests
{
    [Test]
    public void AnOwnerCacheEntry_IsKeptUnderTheOwnersPrefix()
    {
        var owner = Guid.NewGuid();

        Assert.That(ObjectKey.ForOwnerCacheEntry(owner, "trajectory-map-abc.png").Value, Is.EqualTo($"{owner:D}/trajectory-map-abc.png"));
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("../other-owner/x.png")]
    [TestCase("/x.png")]
    [TestCase("nested/x.png")]
    public void AnOwnerCacheEntry_RejectsANameThatCouldLeaveTheOwnersPrefix(string fileName)
    {
        Assert.Throws<DomainException>(() => ObjectKey.ForOwnerCacheEntry(Guid.NewGuid(), fileName));
    }

    [Test]
    public void AnOwnerCacheEntry_NeedsAnOwner()
    {
        Assert.Throws<DomainException>(() => ObjectKey.ForOwnerCacheEntry(Guid.Empty, "x.png"));
    }
}
