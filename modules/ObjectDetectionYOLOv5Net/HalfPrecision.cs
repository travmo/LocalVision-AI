using System;

namespace CodeProject.AI.Modules.ObjectDetection.YOLOv5
{
    /// <summary>
    /// Converts between 32-bit floats and IEEE 754 half-precision bit patterns, so FP16 ONNX
    /// models can be fed and read without changing the FP32 pre- and post-processing.
    /// Dependency-free so it can be unit tested without ONNX Runtime.
    /// </summary>
    public static class HalfPrecision
    {
        /// <summary>
        /// Writes the half-precision bit pattern of each value in <paramref name="source"/>.
        /// </summary>
        public static void ToHalfBits(ReadOnlySpan<float> source, Span<ushort> destination)
        {
            if (destination.Length < source.Length)
                throw new ArgumentException("Destination is shorter than source.", nameof(destination));

            for (int i = 0; i < source.Length; i++)
                destination[i] = BitConverter.HalfToUInt16Bits((Half)source[i]);
        }

        /// <summary>
        /// Reads half-precision bit patterns back into 32-bit floats.
        /// </summary>
        public static void FromHalfBits(ReadOnlySpan<ushort> source, Span<float> destination)
        {
            if (destination.Length < source.Length)
                throw new ArgumentException("Destination is shorter than source.", nameof(destination));

            for (int i = 0; i < source.Length; i++)
                destination[i] = (float)BitConverter.UInt16BitsToHalf(source[i]);
        }
    }
}
