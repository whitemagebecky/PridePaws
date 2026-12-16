# Pride Paws

**Leave a little pride wherever you go.**

Pride Paws is a cosmetic Dalamud plugin for FINAL FANTASY XIV that leaves fading, pride-colored animal paw prints on your minimap and world map as you explore Eorzea.

## Features

- Puppy, kitty, and rabbit paw prints.
- Multiple LGBTQ+ pride color palettes.
- Adjustable paw print size, duration, and placement interval.
- Independent minimap and world map settings.
- Alternating paw prints that gradually fade over time.

## Installation

1. Open Dalamud Settings using `/xlsettings`.
2. Navigate to the Experimental tab.
3. Add the following URL to your Custom Plugin Repositories:
https://raw.githubusercontent.com/whitemagebecky/PridePaws/main/pridepaws.json
4. Save your settings.
5. Open the Dalamud Plugin Installer using `/xlplugins`.
6. Search for Pride Paws and install it.

Pride Paws is independently distributed and is not available through the official Dalamud plugin repository.

## Building from Source

### Prerequisites

- FINAL FANTASY XIV with XIVLauncher and Dalamud installed.
- .NET 10 SDK.
- A compatible C# development environment, such as Visual Studio.

### Building

1. Clone this repository.
2. Open `PridePaws.slnx`.
3. Build the solution.
4. Locate the compiled plugin in `PPPlugin/bin/x64/Debug/` or the corresponding Release directory.
5. Add `PridePaws.dll` to your Dalamud Dev Plugin Locations to test it in-game.

## Feedback and Contributions

Bug reports, suggestions, and constructive code reviews are welcome.

Feedback regarding native UI integration, unmanaged memory management, and texture ownership is particularly appreciated.

## Acknowledgments

- [Dalamud](https://github.com/goatcorp/Dalamud) — Plugin framework.
- [SamplePlugin](https://github.com/goatcorp/SamplePlugin) — Initial project template.
- [KamiToolKit](https://github.com/MidoriKami/KamiToolKit) by MidoriKami and contributors — Technical reference for native UI node management, texture handling, and rendering integration.

## AI-Assisted Development

Pride Paws was developed with AI assistance, including implementation, debugging, documentation, and code review. The plugin has been manually tested and iteratively refined throughout development. Art assets were not AI generated.

## License

Copyright (C) 2026 WhiteMageBecky

Pride Paws, including its original artwork, is licensed under the GNU Affero General Public License v3.0. See [LICENSE.md](LICENSE.md) for details.