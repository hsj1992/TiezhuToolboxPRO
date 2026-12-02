using System;
using System.Drawing;
using System.Windows.Forms;
using Xunit;

namespace TiezhuToolbox.Tests;

public class FlowLayoutPrecisionTests
{
    [Theory]
    [InlineData(1000, 14, 2)]
    [InlineData(980, 14, 2)]
    [InlineData(1500, 21, 2)]
    [InlineData(600, 14, 1)]
    public void TestColumnWrapping(int available, int gap, int expectedColumns)
    {
        var grid = new FlowLayoutPanel
        {
            Location = new Point(20, 20),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = Padding.Empty
        };

        var columns = available >= (expectedColumns == 2 ? 980 : 2000) ? 2 : 1;
        // Formula test A: (available - gap) / 2
        // If columns == 2, total width of 2 items = 2 * cardWidth + 2 * gap = available + gap > available!
        // Let's test if formula B: (available - (columns * gap)) / columns works cleanly
        var cardWidth = columns == 2 ? (available - gap * 2) / 2 : available - gap;

        for (int i = 0; i < 5; i++)
        {
            var card = new Panel { Size = new Size(cardWidth, 200), Margin = new Padding(0, 0, gap, gap) };
            grid.Controls.Add(card);
        }

        grid.MaximumSize = new Size(available, 0);
        grid.Width = available;

        using var form = new Form { Size = new Size(2000, 2000) };
        form.Controls.Add(grid);
        form.Show();
        Application.DoEvents();

        // Check Card 0 and Card 1 positions
        if (expectedColumns == 2)
        {
            Assert.Equal(0, grid.Controls[0].Location.Y);
            Assert.Equal(0, grid.Controls[1].Location.Y);
            Assert.True(grid.Controls[2].Location.Y > 0, "Card 2 should wrap to next row");
            Assert.Equal(grid.Controls[0].Location.X, grid.Controls[2].Location.X);
            Assert.Equal(grid.Controls[1].Location.X, grid.Controls[3].Location.X);
        }
        else
        {
            Assert.Equal(0, grid.Controls[0].Location.Y);
            Assert.True(grid.Controls[1].Location.Y > 0, "Card 1 should wrap in 1 column");
        }

        foreach (Control card in grid.Controls)
        {
            Assert.True(card.Right <= available, $"Card Right {card.Right} exceeded available {available}");
        }
    }
}
