// The page's checks of an IFC put beside another model by shared coordinates: RevoBIM.RevitViewer.exe --view ifc <png> <this file>. publish.ps1 runs them.
(() => {
  const v = window.viewer, out = [], check = (what, ok) => out.push((ok ? 'PASS ' : 'FAIL ') + what);
  const all = [...Array(v.state.total).keys()], of = name => all.find(i => v.cell(i, 4) === name), facts = i => Array.from({ length: 8 }, (_, c) => v.cell(i, c)).join('|');
  const wall = of('Wall one'), glass = of('Window one');
  check('an IFC stands beside a Revit model', v.state.models === 2 && v.state.total === 41);
  check('its wall has its facts: ' + facts(wall), facts(wall) === '4711|Walls||Brick 200|Wall one|IfcWall|Roof level|0000000000000000000008');
  check('and its window: ' + facts(glass), /^#46\|Windows\|\|\|Window one\|IfcWindow\|Roof level\|/.test(facts(glass).replace('|Window one|Window one|', '||Window one|')));
  // The first model's first corner is nought on the page. North is away from the viewer.
  const size = v.size(wall), want = [9.8, 2, -9, 10, 5, -5];
  check('it is where the map puts it, turned and in metres: ' + size.map(n => n.toFixed(2)).join(' '), size.every((n, i) => Math.abs(n - want[i]) < 0.01));
  const model = [...v.models.values()][1];
  check('its insertion point can be changed, and that of the first is no question: ' + model.how, model.how === 'Shared coordinates' && document.querySelectorAll('.model button[title^="Insertion point"]').length === 1);
  // Solid, pale and glass; the fourth, for colours given here that are see-through (CoordScape 1.10), is not drawn while there are none.
  check('glass is seen through', model.lumps.filter(l => l.material.visible).length === 3 && model.lumps.length === 4);
  return out.join('\n');
})();