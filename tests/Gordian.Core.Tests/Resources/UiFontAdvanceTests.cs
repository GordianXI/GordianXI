// tests/Gordian.Core.Tests/Resources/UiFontAdvanceTests.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Resources.Ui;
using Xunit;

namespace Gordian.Core.Tests.Resources
{
    /// <summary>#724: glyph advances are measured once, and drawing never builds a texture name or a boxed enumerator.</summary>
    public class UiFontAdvanceTests
    {
        private static UiSpritePart Part(short left, short right, string texture = "font    fontshp ") => new()
        {
            TopLeft = new UiPoint(left, 0),
            TopRight = new UiPoint(right, 0),
            BottomLeft = new UiPoint(left, 12),
            BottomRight = new UiPoint(right, 14),
            TextureName = texture,
        };

        private static UiFont Font()
        {
            var images = new List<UiImage>
            {
                new() { Parts = [Part(0, 4)] },             // space
                new() { Parts = [Part(0, 6), Part(1, 9)] }, // '!': the widest part's right edge
                new() { Parts = [] },                       // double quote: no glyph
                new() { Parts = [Part(2, 7)] },             // '#'
            };
            return new UiFont(new UiElementGroup { Name = "fontshp", Images = images });
        }

        [Fact]
        public void GetAdvance_IsTheWidestPartsRightEdge()
        {
            var font = Font();
            Assert.Equal(4, font.GetAdvance(' '));
            Assert.Equal(9, font.GetAdvance('!'));
            Assert.Equal(0, font.GetAdvance('"'));
            Assert.Equal(7, font.GetAdvance('#'));
            Assert.Equal(0, font.GetAdvance('\u0001'));
            Assert.Equal(0, font.GetAdvance('Z'));
            Assert.Equal(4 + 9 + 7, font.MeasureWidth(" !#"));
            Assert.Equal(14, font.LineHeight);
        }

        [Fact]
        public void MeasureWidth_AllocatesNothing()
        {
            var font = Font();
            font.MeasureWidth(" !#");
            long before = GC.GetAllocatedBytesForCurrentThread();
            int total = 0;
            for (int i = 0; i < 1000; i++) total += font.MeasureWidth(" !#! # ");
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.True(total > 0);
        }

        [Theory]
        [InlineData("MENU    yubi    ", "yubi")]
        [InlineData("menu    hfr1    ", "hfr1")]
        [InlineData("colorbal", "colorbal")]
        [InlineData("", "")]
        public void TrimmedTextureName_IsTakenWhenThePartIsMade(string resourceId, string trimmed)
        {
            var part = Part(0, 1, resourceId);
            Assert.Equal(trimmed, part.TrimmedTextureName);
            Assert.Equal(UiResourceLibrary.TrimResourceName(resourceId), part.TrimmedTextureName);
            Assert.Same(part.TrimmedTextureName, part.TrimmedTextureName);
        }
    }
}
