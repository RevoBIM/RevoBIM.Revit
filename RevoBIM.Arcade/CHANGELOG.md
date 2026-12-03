# RevoBIM Arcade — changelog

## 0.3.0 - 2026-12-03 - High scores beside the game, Tetris levels, walled Snake

- **High scores.** The open game's top 10 sit in a panel to the right of the board, best first; a score you have just set shows in orange. The window opens wider (980 x 580) to make room.
- **Tetris levels.** The level is at the top of the right-hand panel, above the score, with how far it is to the next. It goes up every 10 lines or every minute of play, whichever comes first (top level 20), and each level falls faster. "LEVEL n" shows across the grid as it goes up.
- **Tetris four-row clear.** Four rows at once flash white and gold for a moment, with "TETRIS!" across the grid, then disappear.
- **Tetris soft drop.** Holding Down now drops 10 rows a second (was 25), so there is time to slide the piece over at the last moment; the lock delay still runs once it lands.
- **Snake walls.** A wall runs round the board with a three-cell gap in the middle of each side. Running into the wall ends the game; going out through a gap brings the snake back in through the gap on the opposite side.

## 0.2.2 - 2026-11-15 - Cleaner picker

- **Picker.** Colourful, shaded icons (drawn in code, IconKit); no title or help text, just the game cards. The default-game star sits on the right of each card; the pill button and the header star are gone.
- **Tetris.** Space rotates, a double tap of Up drops the piece to the bottom (one tap does nothing).
- **Hello removed.** The placeholder game is gone; launch checks use Tetris.

## 0.2.1 - 2026-11-15 - Snake

- **Picker.** Each game card has an icon (drawn from path data, themed), and the window crops to the cards. A game opens at the size it last had.
- **Snake.** Ported from the pyRevit egg: same grid, speed, scoring, ranks and sign-offs; segments slide between cells. Rules in `SnakeModel`, checked by the selftest.

## 0.2.0 — 2026-11-15 — Pacman, Tetris and a default game

- **Pacman.** Ported from the pyRevit egg: same maze, ghost targeting, speeds, scoring and ranks. One
  life. Logic on a fixed 33 ms step, drawn every frame between the last two steps.
- **Tetris.** New. 7-bag, wall kicks, landing shadow, hold-to-repeat, soft and hard drop, lock delay,
  levels. Rules are in `TetrisModel`, checked headless by the selftest.
- **Default game.** A star on each picker card, and on the header while a game is open, marks the
  game the arcade starts with. Starting with no `--game` opens it; no default shows the picker;
  an unknown `--game` still shows the picker with a note. Esc leaves a game for the picker, where
  the star can be moved. Saved as `DefaultGame` in `settings.json`.
- **Shared drawing.** `FixedStep` and `Kit` (rects, circles, labels, banners, wedges) so a game
  stays small. Game colours are theme brush keys in both palettes.
## 0.1.0 â€” 2026-11-15 â€” the base

A standalone Windows arcade that runs outside Revit. This release is the base only:
the shell, the game contract and the shared services, with a placeholder game. No real
game is ported yet.

- **Standalone.** C# .NET 8 WPF, one self-contained `RevoBIM.Arcade.exe` (win-x64). No Revit or
  pyRevit reference, so one build covers Revit 2023, 2024, 2025, 2026 and 2027, and it runs with
  Revit closed.
- **Game contract.** `IArcadeGame` (`Key`, `DisplayName`, `Start(GameHost)`, `Stop()`, optional
  `Hints`). A game is one folder under `Games\` and one line in `GameRegistry`.
- **Shared services.** Game loop, input, score and settings storage, theme, window shell,
  shrink-to-taskbar drawer, launch parsing, single instance.
- **Launch contract.** `--game <key> --theme <light|dark> [--owner-x --owner-y --owner-w --owner-h]`.
  No arguments or an unknown key shows the picker. Bad input is ignored, never fatal.
- **Single instance.** A named mutex. A second launch passes its game key to the running window
  and exits.
- **Themes.** Dark (#3B4453 body, #333B49 cards, #222933 bars, #F5F5F5 text, #2D5B80 selection)
  and light (the Sheet Manager light palette), as two brush dictionaries. No literal colours in
  layouts.
- **Shrink to the taskbar.** Ported from the Addin Manager drawer: slides down to a floating bar,
  the button becomes a green up arrow, Esc / Enter / F11 / Ctrl+Shift+H / double click reopen it.
- **Logo easter egg.** Three slow clicks (each 250 ms to 2000 ms after the last), the same rule as
  the Revit side. It returns to the game picker.
- **Hello** placeholder game (a bouncing square) proves the registry and launch path.
- **Storage.** `%APPDATA%\RevoBIM\arcade\settings.json` and `scores.<game>.json`. The old
  `easter_egg*.txt` files are not read; scores start fresh.
- **Bench.** `tools\selftest.ps1` (logic, repo and launch checks).

