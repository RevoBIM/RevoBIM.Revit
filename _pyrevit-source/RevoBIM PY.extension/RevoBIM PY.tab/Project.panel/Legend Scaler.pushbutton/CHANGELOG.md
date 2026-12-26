# Legend Scaler

## 1.1.3 - 26 December 2026

- Fixed: when every family in a legend had a room calculation point, no
  insertion point could be settled and the calculation dots were lined up
  instead. All families now count, and the insertion point always wins.

## 1.1.2 - 26 December 2026

- Fixed: families with a room calculation point were put out of line, because
  its dot was taken for part of the symbol. It is now ignored: the family's
  insertion point is found first and the symbol there is what is held.
- The debug log says where each family's insertion point was found.

## 1.1.1 - 26 December 2026

- Fixed: families whose symbol is set off from their body drifted out of line.
  The symbol itself is now found and held in place.
- Exploded DWG blocks are named SCH_IMPORT_<block name>.

## 1.1.0 - 26 December 2026

- DWG import blocks are pointed out, with a choice to explode, scale and
  regroup each one. In 1.0.0 they kept their real size and swamped the page.
- Every family's printed size is measured after a run, and told when it is
  more than 2.5 times different.
- Families can be redrawn as lines too, with a tick (off by default).
- After a run the window shrinks away and a small bar asks if the change is
  right. Confirm closes the tool, Change opens it again.
- Custom scale section, with a name to show in place of the scale (N.T.S.).
- Warnings say how many times larger or smaller something will print.

## 1.0.0 - 24 December 2026

First version.

- Changes the scale of a legend or drafting view and keeps its layout: every
  text note, symbol, tag and family stays where it was on paper.
- Text boxes keep their width on paper, and each is measured to prove it.
- Lines, filled regions, line based items, images, CAD imports and wall or
  pipe samples are resized to suit. This can be turned off, and starts off in
  a view with dimensions.
- The view keeps its place on every sheet it is on.
- Before and after preview at one paper size, with a warning when families
  will run into what is next to them.
- Detail groups are opened, scaled and grouped again.
- Auto, dark and light themes, full screen, and shrink to taskbar.
