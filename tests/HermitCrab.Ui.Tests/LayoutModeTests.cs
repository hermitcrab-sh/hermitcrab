using HermitCrab.Ui.Shell;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class LayoutModeTests
{
    [TestMethod]
    [DataRow(156, LayoutMode.Wide)]
    [DataRow(120, LayoutMode.Wide)]
    [DataRow(119, LayoutMode.Narrow)]
    [DataRow(80, LayoutMode.Narrow)]
    [DataRow(60, LayoutMode.Narrow)]
    [DataRow(59, LayoutMode.Compact)]
    public void The_layout_follows_the_designs_breakpoints(int columns, LayoutMode layout)
    {
        LayoutModeExtensions.ForWidth(columns).Should().Be(layout);
    }
}
