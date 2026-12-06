// tests/Gordian.Engine.Tests/Ui/AugmentSourcesCollection.cs
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// Tests that set the process-wide augment sources (<c>StockUiAugments.Strings</c>, #800) to check a window's augment
    /// page: they run on their own, after the parallel collections, so no other test describes an item while they are set.
    /// </summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class AugmentSourcesCollection
    {
        public const string Name = "AugmentSources";
    }
}
