# Changelog

The version is `<Version>` in `src/RevitFamilyRecipes.csproj`. The window reads it from there.

## 0.3.1 (23 December 2026)
- First build with the .NET SDK on real Windows. The bench passes there and nothing in the tool had to be fixed, only one compiler warning.
- `tools\publish.ps1`: bench, build, copy to `publish\`; `-Deploy` also copies to `%AppData%\RevoBIM\FamilyRecipesApp\`.
- **Family Recipes** button in the RevoBIM add-in's Family Tools dropdown (add-in 0.181.0) opens the deployed app.

## 0.3.0 (22 December 2026)
- **Line styles**: choose, create, rename and delete them in Sketch symbol, each with its own colour, line weight and pattern, including custom dash patterns. They become Revit object styles (subcategories) and are remembered for the next sketch.
- Colour picker for lines, fills and text: a palette or an exact RGB value.
- **Build as**: generic annotation (paper size) or detail item (real size), suggested from the family's category and always changeable. Changing it rescales the drawing so it looks the same.
- **Reference planes** on detail items and symbol lines: tie an edge to a parameter, type a size and watch it stretch. Items can follow an edge as one piece. Circles can take a diameter parameter.
- Attach the symbol inside the family, in a chosen view and at chosen detail levels, or keep it separate.
- Fixed: symbol lines for plan, front and side were drawn in paper millimetres. They are now real size, as Revit needs.

## 0.2.0 (22 December 2026)
- **Sketch symbol** window: lines, rectangles, circles, arcs, filled regions, text and labels, with reference lines through the insertion point and a 2.5 mm grid that can be hidden or resized.
- Text types with font, height, width factor, bold, italic, underline and background; justification, rotation and wrap width.
- Labels with parameter, sample value, prefix, suffix, type or instance, and a note telling Claude what the label is for.
- PDF, image, DWG and DXF underlays: show or hide, move, rotate, set the width, or scale by two points.
- **Make linework from it**: exact lines from a DWG, DXF or vector PDF, traced lines from a picture. All can be edited afterwards.
- Sketched lines go into the recipe exactly as drawn. Claude only decides which parameter each label reads.
- Filter the main list by family name and category.
- Family request form and `catalogue-hook/FamilyRequestHook.cs`, ready to drop into the Family Catalogue.

## 0.1.0 (22 December 2026)
- Master list of families to build, saved as you go.
- Add family page: name, description, category by discipline, Family Basis and Symbols columns with zoomable PDF and image previews, symbol description.
- Build button: Claude Code reads each ticked family and writes a recipe.
- Recipe page: every value beside where it was read, editable, with approval blocked while anything is missing.
- Import of `.familyrequest` files, ready for the Family Catalogue.
- Dark, light and auto theme, shrink to taskbar, full screen.
- Not included yet: building the .rfa in Revit.
