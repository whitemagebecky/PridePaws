using Dalamud.Interface.Textures.TextureWraps;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace PridePaws;

// Holds images and palettes that are available to be used. Has defaults set, too. 
internal static class PawPrintDesign
{
    // Key used when the saved animal/palette does not exist
    internal const string DefaultAnimal = "puppy";
    internal const string DefaultPalette = "trans";

    private static readonly string PawPrintDirectory =
        Path.Combine(Plugin.PluginInterface.AssemblyLocation.Directory!.FullName, "PawPrints");

    // Full path of an image inside the PawPrints folder
    private static string Image(string fileName) => Path.Combine(PawPrintDirectory, fileName);

    // The rabbit uses two images, each listed twice below (front, front, back, back) to imitate hopping.
    private static readonly string RabbitFrontImage = Image("RabbitFront.png");
    private static readonly string RabbitBackImage = Image("RabbitBack.png");

    // Image files for each animal, in the order they are used. The renderer
    // picks file (sequence % count), so a longer list gives a repeating
    internal static readonly Dictionary<string, string[]> PawPrintPaths = new()
    {
        [DefaultAnimal] = new string[] { Image("Puppy.png") },
        ["kitty"] = new string[] { Image("Kitty.png") },
        ["rabbit"] = new string[]
        {
            RabbitFrontImage,
            RabbitFrontImage,
            RabbitBackImage,
            RabbitBackImage
        }
    };

    // Normalizes RGB color channels from 0-255 to 0-1.
    private static Vector3 Rgb(float red, float green, float blue) =>
        new Vector3(red, green, blue) / 255f;

    // Pride flag palettes.
    internal static readonly Dictionary<string, Vector3[]> PrideColors = new()
    {
        [DefaultPalette] = new Vector3[] 
        {
            Rgb(91f, 206f, 250f),
            Rgb(245f, 169f, 184f),
            Rgb(255f, 255f, 255f),
            Rgb(245f, 169f, 184f),
            Rgb(91f, 206f, 250f)
        },
        ["rainbow"] = new Vector3[]
        {
            Rgb(228f, 3f, 3f),
            Rgb(255f, 140f, 0f),
            Rgb(255f, 237f, 0f),
            Rgb(0f, 128f, 38f),
            Rgb(36f, 64f, 142f),
            Rgb(115f, 41f, 130f)
        },
        ["lesbian"] = new Vector3[]
        {
            Rgb(213f, 45f, 0f),
            Rgb(239f, 118f, 39f),
            Rgb(255f, 255f, 255f),
            Rgb(181f, 86f, 144f),
            Rgb(163f, 2f, 98f)
        },
        ["pansexual"] = new Vector3[]
        {
            Rgb(255f, 33f, 140f),
            Rgb(255f, 216f, 0f),
            Rgb(33f, 177f, 255f)
        },
        ["asexual"] = new Vector3[]
        {
            Rgb(0f, 0f, 0f),
            Rgb(163f, 163f, 163f),
            Rgb(255f, 255f, 255f),
            Rgb(128f, 0f, 128f)
        },
        ["bisexual"] = new Vector3[]
        {
            Rgb(214f, 2f, 112f),
            Rgb(155f, 79f, 150f),
            Rgb(0f, 56f, 168f)
        },
        ["nonbinary"] = new Vector3[]
        {
            Rgb(252f, 244f, 52f),
            Rgb(255f, 255f, 255f),
            Rgb(156f, 89f, 209f),
            Rgb(44f, 44f, 44f)
        },
        ["genderfluid"] = new Vector3[]
        {
            Rgb(255f, 118f, 164f),
            Rgb(255f, 255f, 255f),
            Rgb(192f, 17f, 215f),
            Rgb(0f, 0f, 0f),
            Rgb(47f, 60f, 190f)
        },
        ["aromantic"] = new Vector3[]
        {
            Rgb(61f, 165f, 66f),
            Rgb(167f, 211f, 121f),
            Rgb(255f, 255f, 255f),
            Rgb(169f, 169f, 169f),
            Rgb(0f, 0f, 0f)
        },
        ["agender"] = new Vector3[]
        {
            Rgb(0f, 0f, 0f),
            Rgb(185f, 185f, 185f),
            Rgb(255f, 255f, 255f),
            Rgb(184f, 244f, 131f),
            Rgb(255f, 255f, 255f),
            Rgb(185f, 185f, 185f),
            Rgb(0f, 0f, 0f)
        },
        ["intersex"] = new Vector3[]
        {
            Rgb(255f, 216f, 0f),
            Rgb(121f, 2f, 170f),
            Rgb(255f, 216f, 0f),
            Rgb(121f, 2f, 170f),
            Rgb(255f, 216f, 0f)
        }
    };

    // Returns the requested palette or the default if missing or empty.
    internal static Vector3[] GetPalette(string paletteName)
    {
        if (PrideColors.TryGetValue(paletteName, out var palette) && palette.Length > 0)
        {
            return palette;
        }

        return PrideColors[DefaultPalette];
    }

    // Selects the animal's image based on the print sequence.
    // Falls back to the default animal if missing or empty.
    // Returns null if the texture is not available.
    internal static IDalamudTextureWrap? GetPawPrintImage(string animal, int sequence)
    {
        if (!PawPrintPaths.TryGetValue(animal, out var paths) || paths.Length == 0)
        {
            paths = PawPrintPaths[DefaultAnimal];
        }

        int textureIndex = sequence % paths.Length;
        string imagePath = paths[textureIndex];

        return Plugin.TextureProvider.GetFromFile(imagePath).GetWrapOrDefault();
    }
}
