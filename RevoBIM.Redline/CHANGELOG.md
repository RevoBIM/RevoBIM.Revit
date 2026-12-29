# Changelog

## 0.5.0, 29 December 2026

Screen snips, two-letter shortcuts and a folding side panel.

- Snip the screen: Ctrl+Shift+F from anywhere in Windows, SN or the Snip button. Drag a box, then Edit in Redline, Copy or Save as. A small helper by the clock listens for the shortcut, also when Redline is closed. The shortcut can be changed or switched off in Settings.
- A snip, or any picture that is opened or dropped in, becomes a tab with all the markup tools. Pull the orange handles on its edge, or press More canvas, for clear space round it. Save as makes a PNG, JPG or PDF; Copy picture (Ctrl+C) copies it with its markups. Snips are kept in Redline\Snips.
- Two-letter shortcuts for every tool, as in Revit: MV Move, CC Copy, CA canvas dark or light, RC rev cloud and so on. They can be changed in Settings. The old one-letter keys are gone.
- Hover over a tool for its name, its shortcut and what it does. Icons on every button at the top; the words go when there is no room.
- Rev cloud draws a box and Polyline cloud goes round clicked corners. The arc radius is set in mm on paper.
- The side panel slides away to a strip with its sections named down the side; click one to open it there.
- Comments have a small picture each, groups fold, and they can be grouped by type or status and put in date or page order.
- Redline can be chosen for PDF files in Windows. Windows leaves the choice to the user; Settings opens the right page.

## 0.4.0, 26 December 2026

Drafting tools and a comments panel.

- Move, Copy, Rotate, Scale, Mirror, Offset, Trim, Extend and Join, for markups. They ask for each step beside the drawing. Trim, Extend and Offset work on lines and shapes, not on the drawing itself.
- Ortho (F8) and Polar (F10, 5 to 90 degrees). Type 50, 50<30 or 30,20 for an exact length, in mm on paper.
- A box dragged to the right picks what is wholly inside, to the left whatever it touches. In Select, hold Shift to drag one.
- The Markups list is now Comments: every comment in the PDF, from any program, with who, when, replies and status, by person, date or page. Tick boxes show or hide one, a group or all, on screen and in prints; the file is not changed. Export makes a table for Excel.
- Replies made in other programs are kept when one of our markups is changed.
- New icon: a red R. Desktop shortcut in the installer.

## 0.3.0, 26 December 2026

Drawing tools, and a new canvas.

- Tools beside the drawing: cloud, arrow, callout, text, line, rectangle, ellipse, polyline, polygon, pen and highlight, each with a letter key. Colour, line width, text size, opacity, fill and a comment. Pick, move, reshape, copy, paste, undo and redo.
- A Markups list beside the pages, with other programs' markups in it too. Those are shown and kept, not changed.
- Save and Save as write standard PDF markups. The new file is checked against the drawing before it takes its place, and the old one is kept in Redline\Backups. Unsaved markups are put back after a crash.
- Prints include the markups, saved or not.
- Moving and zooming no longer draw the page again: finished tiles stay on the graphics card and only their place changes. The wheel glides. Up to six copies of the PDF engine draw tiles side by side.
- The debug log has the real frame rate after each move.

## 0.2.0, 26 December 2026

The viewer is finished. No markups yet.

- Print to scale (Ctrl+P): fit, 100%, 50%, 25% or any percentage, pages, copies, a preview, what 1:50 becomes, and a warning when the edges would be cut off. Prints in the drawing's own colours unless told otherwise.
- Bookmarks and layers beside the pages. Switching a layer changes the screen and prints, never the file.
- Info: the file's properties, the page's size and warnings (signed, protected, forms, scripts, attachments, missing fonts, parts that could not be drawn).
- Settings window: window colours, paper, how dark dark paper is, memory.
- One Redline at a time: opening another file brings the open window forward with it in a new tab.
- Redline button in Revit's Sheet Tools, and a place in the RevoBIM Tools installer.

## 0.1.0, 26 December 2026

The first version with a window. Viewer only.

- PDFs in tabs, by Open, drag and drop, or the recent list. Page strip on the left.
- Zoom to the cursor, pan, fit page, fit width, zoom window, turn the view.
- Paper: Original, Dark or Follow theme (Ctrl+I), with Keep colours or Full invert. The file is never changed.
- Search with every result marked.
- House window: Auto, Dark and Light, shrink to the taskbar, full screen, debug log.
