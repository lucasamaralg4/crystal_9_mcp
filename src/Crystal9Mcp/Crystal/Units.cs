using System;

namespace Crystal9Mcp.Crystal
{
    /// <summary>
    /// Conversao de unidades do RDC. Todo o layout do Crystal 9 (Left/Top/Width/Height,
    /// margens, altura de secao) e expresso em TWIPS inteiros.
    /// </summary>
    internal static class Units
    {
        public const double TwipsPerInch = 1440.0;
        /// <summary>1440 / 2.54 = 566,929... (arredonda para os 567 twips/cm usados na pratica).</summary>
        public const double TwipsPerCm = TwipsPerInch / 2.54;
        public const double TwipsPerMm = TwipsPerCm / 10.0;

        public static double ToMm(int twips) { return Math.Round(twips / TwipsPerMm, 2); }
        public static double ToCm(int twips) { return Math.Round(twips / TwipsPerCm, 3); }
        public static double ToInch(int twips) { return Math.Round(twips / TwipsPerInch, 4); }

        public static int FromMm(double mm) { return (int)Math.Round(mm * TwipsPerMm, MidpointRounding.AwayFromZero); }
        public static int FromCm(double cm) { return (int)Math.Round(cm * TwipsPerCm, MidpointRounding.AwayFromZero); }
        public static int FromInch(double inch) { return (int)Math.Round(inch * TwipsPerInch, MidpointRounding.AwayFromZero); }
    }
}
