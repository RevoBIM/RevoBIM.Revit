# Changelog

The version is `<Version>` in `src/RevitFamilyRecipes.csproj`. The window reads it from there.

## 0.6.0 (23 December 2026)
- The disciplines are the Family Catalogue's, with its names, order, icons and colours: Mechanical & Plumbing, Electrical, Hangers, Architecture, Structure, Civil, Detail Symbols and Misc. 53 categories, each under one discipline. Tags are left out: they are not built from datasheets.
- Families already in the list, and requests from an older form, move to the new discipline by their category.
- `disciplines.json` needs only names and categories. `icon` and `trade` are for a discipline of your own.

## 0.5.0 (23 December 2026)
- Every category has its symbol, the same one as in the Family Catalogue: in the category list (Add family and the request form), on each row of the main list and in the category filter.

## 0.4.1 (23 December 2026)
- In the RevoBIM Tools installer, as a ticked option with a Start menu shortcut (add-in 0.184.0).
- Runs on .NET 10, which is inside the published app: a colleague's PC needs nothing else installed. (.NET 8 support ended in November 2026.)

## 0.4.0 (23 December 2026)
- The Family Catalogue's **Request content** button opens the request form (Family Catalogue 1.10.0, add-in 0.183.0).
- The form lists everything still needed, all at once and as you type: name, email, family name, description, category, datasheet, symbol. New optional field: product web page.
- Before the email opens, the request file is imported into a throwaway folder and every file in it is opened. If that fails, nothing is sent and the form says why.
- The email lists every field and the attached files. If no mail program opens, the form says where the file is and who to send it to.
- Your name and email are remembered for the next request.
- An imported family shows who asked, their email and the web page, and its row says if anything is missing.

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
