using System;

using CodeProject.AI.Modules.ObjectDetection.YOLOv5;

namespace CodeProject.AI.SDK.Tests
{
    public class HalfPrecisionTests
    {
        [Fact]
        public void PixelValuesRoundTripWithinHalfPrecision()
        {
            // Every normalized 8-bit pixel value the scorer produces.
            var source = new float[256];
            for (int i = 0; i < source.Length; i++)
                source[i] = i / 255f;

            var bits = new ushort[source.Length];
            var back = new float[source.Length];
            HalfPrecision.ToHalfBits(source, bits);
            HalfPrecision.FromHalfBits(bits, back);

            for (int i = 0; i < source.Length; i++)
                Assert.InRange(Math.Abs(back[i] - source[i]), 0f, 0.0005f);
        }

        [Fact]
        public void KnownBitPatternsMatchIeeeHalf()
        {
            var bits = new ushort[4];
            HalfPrecision.ToHalfBits(new[] { 0f, 1f, -2f, 0.5f }, bits);
            Assert.Equal(new ushort[] { 0x0000, 0x3C00, 0xC000, 0x3800 }, bits);

            var floats = new float[2];
            HalfPrecision.FromHalfBits(new ushort[] { 0x3C00, 0x5640 }, floats);
            Assert.Equal(new[] { 1f, 100f }, floats);   // 0x5640 is 100 in half precision
        }

        [Fact]
        public void LargeDetectionValuesSurviveConversion()
        {
            // YOLOv5 box coordinates are in input pixels (up to 640 or 1280); half precision
            // keeps them to within half a pixel, which does not move a detection box.
            var bits = new ushort[2];
            var back = new float[2];
            HalfPrecision.ToHalfBits(new[] { 639.4f, 1279.9f }, bits);
            HalfPrecision.FromHalfBits(bits, back);
            Assert.InRange(Math.Abs(back[0] - 639.4f), 0f, 0.5f);
            Assert.InRange(Math.Abs(back[1] - 1279.9f), 0f, 0.5f);
        }

        [Fact]
        public void ShortDestinationIsRejected()
        {
            Assert.Throws<ArgumentException>(() => HalfPrecision.ToHalfBits(new float[3], new ushort[2]));
            Assert.Throws<ArgumentException>(() => HalfPrecision.FromHalfBits(new ushort[3], new float[2]));
        }
    }
}
