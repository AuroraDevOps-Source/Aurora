import { readFileSync } from 'node:fs';
import vm from 'node:vm';
import assert from 'node:assert/strict';

const markers = [], routeLayers = [], maps = [], lines = [];
let routeLineCount = 0;
const layerObject = () => ({ addTo(target) { target.layers.add(this); return this; }, bindPopup(text) { this.popup = text; return this; } });
const context = {
    window: {}, setTimeout: action => action(),
    ResizeObserver: class { observe() {} disconnect() {} },
    document: { getElementById: () => ({}), createElement: () => ({ set textContent(value) { this.innerHTML = String(value).replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;'); } }) },
    L: {
        map: () => { const map = { layers: new Set(), removeLayer(layer) { this.layers.delete(layer); }, fitBounds(bounds) { this.bounds = bounds; }, setView() {}, invalidateSize() {}, remove() {} }; maps.push(map); return map; },
        control: { zoom: () => layerObject() }, tileLayer: () => layerObject(),
        layerGroup: () => { const layer = { ...layerObject(), layers: new Set(), removeLayer(item) { this.layers.delete(item); } }; routeLayers.push(layer); return layer; },
        polyline: points => { routeLineCount++; const line = { ...layerObject(), points, setLatLngs(value) { this.points = value; } }; lines.push(line); return line; }, divIcon: options => options,
        marker: (point, options) => { const marker = { ...layerObject(), point, options }; markers.push(marker); return marker; },
        circleMarker: (point, options) => ({ ...layerObject(), point, options }),
        latLngBounds: points => ({ points, isValid: () => points.length > 0 })
    }
};
context.window.L = context.L;
vm.runInNewContext(readFileSync(new URL('../src/Aurora.Client/wwwroot/js/map.js', import.meta.url), 'utf8'), context);
context.window.routeMap.render('map', {
    routes: ['A', 'B'].map((vehicle, index) => ({ vehicle, color: '#2563eb', stops: [{ lat: 39 + index, lon: -94, locationId: '<script>bad</script>', orderIds: ['PRO'], arrival: '9:00 AM', departure: '9:15 AM' }] })),
    dropped: [{ number: 1, orderId: 'LEFT_1', latitude: 39, longitude: -95, reason: '<b>reason</b>' }, { number: 2, orderId: 'LEFT_2', latitude: 39, longitude: -95, reason: 'Window' }]
});
assert.equal(maps.length, 1);
assert.equal(markers.length, 3, 'overlapping red orders share one counted marker');
assert.match(markers[2].options.icon.html, />1, 2</);
assert.match(markers[2].popup, /LEFT_1.*LEFT_2/);
assert.match(markers[0].popup, /&lt;script&gt;/, 'popup metadata is escaped');
context.window.routeMap.filter('A');
assert.equal(maps[0].layers.has(routeLayers[0]), true);
assert.equal(maps[0].layers.has(routeLayers[1]), false);
assert.equal(maps[0].layers.has(markers[2]), true, 'unscheduled marker remains visible');
assert.equal(maps[0].bounds.points.length, 2, 'fit includes selected route and unrouted orders');
context.window.routeMap.filter(null);
assert.equal(maps[0].layers.has(routeLayers[1]), true, 'show all restores hidden route');
assert.equal(maps[0].bounds.points.length, 3);
assert.equal(maps.length, 1, 'filter never rebuilds the map or submits another optimization');
context.window.routeMap.filter('A', false);
assert.equal(maps[0].layers.has(markers[2]), false, 'unrouted markers can be hidden');
assert.equal(maps[0].bounds.points.length, 1, 'hidden orders do not affect route bounds');
context.window.routeMap.setMode(true);
assert.equal(maps[0].layers.has(markers[2]), false, 'road toggle preserves hidden unrouted orders');
context.window.routeMap.filter(null, true, false);
assert.equal(maps[0].layers.has(routeLayers[0]), false, 'unrouted-only hides first manifest');
assert.equal(maps[0].layers.has(routeLayers[1]), false, 'unrouted-only hides second manifest');
assert.equal(maps[0].layers.has(markers[2]), true, 'unrouted-only restores dropped markers');
assert.equal(maps[0].bounds.points.length, 1, 'unrouted-only fits dropped locations');
context.window.routeMap.setMode(false);
assert.equal(maps[0].layers.has(routeLayers[0]), false, 'mode toggle retains unrouted-only selection');
context.window.routeMap.filter(null, false);
assert.equal(maps[0].layers.has(routeLayers[0]), true, 'all manifests restored after unrouted-only');
assert.equal(maps[0].layers.has(markers[2]), false, 'all manifests can exclude unrouted markers');
context.window.routeMap.filter(null);
assert.equal(maps[0].layers.has(markers[2]), true, 'default filter restores unrouted markers');
context.window.routeMap.dispose();
context.window.routeMap.filter('A');
console.log('23 map checks passed: filtering, restoration, persistent red markers, overlap counts, safe popups, and disposal.');

const previousMarkerCount = markers.length, previousLineCount = routeLineCount;
context.window.routeMap.preview('map', [
    { latitude: 39, longitude: -94, id: 'PRO_A', label: '<img src=x>', isDepot: false },
    { latitude: 39, longitude: -94, id: 'PRO_B', label: 'Same address', isDepot: false },
    { latitude: 38, longitude: -94, id: 'DEPOT', label: 'Depot', isDepot: true },
    { latitude: 999, longitude: -94, id: 'BAD', label: 'Invalid', isDepot: false }
]);
assert.equal(markers.length - previousMarkerCount, 2, 'preview groups deliveries and excludes invalid coordinates');
assert.equal(routeLineCount, previousLineCount, 'preview never invents optimized route lines');
assert.match(markers[previousMarkerCount].options.icon.html, />2</);
assert.match(markers[previousMarkerCount].popup, /Unassigned delivery location/);
assert.match(markers[previousMarkerCount].popup, /&lt;img src=x&gt;/);
assert.match(markers[previousMarkerCount + 1].options.icon.html, /depot/);
assert.equal(maps.at(-1).bounds.points.length, 2, 'preview bounds use actual input points');
context.window.routeMap.preview('map', []);
assert.equal(routeLineCount, previousLineCount, 'empty workspace does not render fake routes');
console.log('8 additional input-preview map checks passed.');

context.window.routeMap.render('map', {
    routes: ['A', 'B'].map(vehicle => ({ vehicle, color: '#2563eb', stops: [{ lat: 39, lon: -94 }, { lat: 40, lon: -95 }] })),
    dropped: [{ orderId: 'LEFT', latitude: 38, longitude: -96 }]
});
const roadMap = maps.at(-1), firstLine = lines.at(-2), secondLine = lines.at(-1);
const originalPoints = JSON.stringify(firstLine.points), markerCount = markers.length, mapCount = maps.length;
context.window.routeMap.setRoadRoute('A', [{ latitude: 39, longitude: -94 }, { latitude: 39.7, longitude: -94.6 }, { latitude: 40, longitude: -95 }]);
context.window.routeMap.filter('A');
context.window.routeMap.setMode(true);
assert.equal(firstLine.points.length, 3, 'road mode uses the returned road geometry');
assert.equal(secondLine.points.length, 0, 'unloaded roads never appear as straight-line directions');
assert.equal(roadMap.bounds.points.length, 4, 'fit includes road bends and unrouted orders');
assert.equal(roadMap.layers.has(routeLayers.at(-1)), false, 'toggle preserves manifest selection');
assert.equal(roadMap.layers.has(markers.at(-1)), true, 'road mode retains unscheduled markers');
context.window.routeMap.setMode(false);
assert.equal(JSON.stringify(firstLine.points), originalPoints, 'bird’s-eye restores original stop sequence');
assert.equal(secondLine.points.length, 2, 'bird’s-eye restores unloaded routes');
context.window.routeMap.setMode(true);
assert.equal(firstLine.points.length, 3, 'road geometry is reused across toggles');
assert.equal(markers.length, markerCount, 'toggle preserves every marker');
assert.equal(maps.length, mapCount, 'toggle does not rebuild map');
const selectedRoadLayer = routeLayers.at(-2);
context.window.routeMap.setRoadRoute('A', [{ latitude: 39, longitude: -94 }, { latitude: 40, longitude: -95 }], [
    { description: '<b>Restricted road</b>', latitude: 39, longitude: -94, points: [{ latitude: 39, longitude: -94 }, { latitude: 39.1, longitude: -94.1 }] },
    { description: 'Gate', latitude: 39.2, longitude: -94.2, points: [] }
]);
const restrictionSegment = lines.at(-1);
const gate = [...selectedRoadLayer.layers].find(layer => layer.popup === 'Gate');
assert.ok(selectedRoadLayer.layers.has(restrictionSegment), 'restricted segment is visible on its route');
assert.ok(gate, 'point restriction is marked');
assert.match(restrictionSegment.popup, /&lt;b&gt;/, 'restriction popup escapes provider text');
context.window.routeMap.setMode(false);
assert.equal(selectedRoadLayer.layers.has(restrictionSegment), false, 'road restrictions are hidden in bird’s-eye view');
assert.equal(selectedRoadLayer.layers.has(gate), false, 'point restrictions are hidden in bird’s-eye view');
context.window.routeMap.setMode(true);
assert.equal(selectedRoadLayer.layers.has(restrictionSegment), true, 'returning to roads restores restrictions');
context.window.routeMap.filter('B');
assert.equal(roadMap.layers.has(selectedRoadLayer), false, 'restrictions follow manifest filtering');
context.window.routeMap.setRoadRoute('A', [{ latitude: 39, longitude: -94 }, { latitude: 40, longitude: -95 }]);
assert.equal(selectedRoadLayer.layers.has(restrictionSegment), false, 'replacing road geometry clears old restrictions');
context.window.routeMap.dispose();
context.window.routeMap.setRoadRoute('A', []);
context.window.routeMap.setMode(true);
console.log('20 road-view checks passed: geometry, restrictions, bounds, toggles, caching, filtering, and disposal.');

context.window.routeMap.render('map', {
    routes: [{ vehicle: 'Manifest 11980', color: '#2563eb', stops: [
        { lat: 32, lon: -96, locationId: 'Customer', orderIds: ['710455'], planned: true, arrival: '11/20 5:45 PM', departure: '11/20 6:15 PM' },
        { lat: 33, lon: -96, locationId: 'Missing schedule', orderIds: ['710456'], planned: true, arrival: 'Not available', departure: 'Not available' }
    ] }], dropped: []
});
assert.match(markers.at(-2).popup, /Planned arrival: 11\/20 5:45 PM/);
assert.match(markers.at(-2).popup, /Planned departure: 11\/20 6:15 PM/);
assert.match(markers.at(-1).popup, /Planned arrival: Not available/);
console.log('3 planned schedule popup checks passed.');
