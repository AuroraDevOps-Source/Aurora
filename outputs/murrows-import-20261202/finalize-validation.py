from pathlib import Path
import json

root = Path(__file__).parent
rows = [json.loads(line) for line in (root / 'nova-verification.txt').read_text(encoding='utf-8-sig').splitlines() if line.startswith('{')]
headers = {r['PBNUM']: r for r in rows if 'PBNUM' in r}
expected = {
    28994945: ('1800, Liberty, IL.pdf', 'ORD3239315', '311238', 27, 1491, 243, 'Liberty Furn', 'Andreas Furn'),
    28996296: ('1975, Craftmaster.pdf', '67995', '43206', 1, 20, 4, 'CRAFTMASTER FURN CO', 'ANDERSONS FURN WHSE'),
    28999324: ('2022, Liberty, GA.pdf', 'DISORD039875', '82227', 1, 132, 18, 'LIBERTY FURN', 'EATON YOUNG FURN'),
    28996080: ('2004, Best Chair, NC.pdf', '101926071', 'B31301', 3, 257, 74, 'BEST CHAIR CO', 'DOWN EAST FURN'),
}
assert set(headers) == set(expected), headers.keys()
assert len([r for r in rows if 'PBNUM' in r]) == 4, 'Duplicate saved PRO'
assert rows[0]['MON$DATABASE_NAME'].lower() == r'D:\db\Murrows\OPERATIONS.FDB'.lower()
for pro, (source, bol, po, pcs, weight, cube, shipper, consignee) in expected.items():
    h = headers[pro]
    assert [h[k] for k in ['PBBOL', 'PBPURORD', 'PBTPIECE', 'PBTWEIGH', 'PB_TTL_CUBE', 'PB_LOCATION', 'PB_STATUS']] == [bol, po, pcs, weight, cube, 'NC', 19]
    stops = {r['OPS_TYPE']: r for r in rows if r.get('OPS_ORDER_ID') == h['PB_ID']}
    assert stops['P']['OPS_NAME'] == shipper
    assert stops['D']['OPS_NAME'] == consignee

receipt_path = root / 'validation.json'
receipt = json.loads(receipt_path.read_text(encoding='utf-8'))
receipt['sharedInstructionsRevision'] = 4
receipt['tests'][1]['retry'] = 'Revision 3: all five shipments extracted without parser failures; Liberty IL duplicate skipped; Craftmaster and Liberty GA reviewed and created; Best Chair retried separately; Parker held.'
receipt['tests'].append({
    'source': 'Murrows - Best Chair validation.pdf', 'pages': 2,
    'sharedInstructionsRevision': 4, 'createdPros': [28996080],
    'result': 'Pickup/delivery direction, Bill To, PO/BOL and totals correct. Reviewed and corrected consignee name/address detail and printed-account notes before saving.'
})
receipt['savedOrders'] = [{'source': expected[pro][0], 'header': h, 'stops': [r for r in rows if r.get('OPS_ORDER_ID') == h['PB_ID']]} for pro, h in headers.items()]
receipt['verification'] = {
    'readOnlyNovaCheckPassed': True,
    'savedCount': 4,
    'duplicatePros': False,
    'parkerHouseSaved': False,
    'normalOrdersUi': 'All four visible with NC terminal and Available status',
    'routing': '0 of 4 available for planning; stop address/map verification required',
    'scope': 'Full 30-page Liberty IL conversion plus representative complete shipments from all five source layouts; not every packet imported',
    'reviewRequired': ['Enter printed Platform Copy PRO', 'Select NC terminal and Available status', 'Check names, addresses, references, billing and notes against document'],
    'masterData': 'Bill-to addresses persisted; no matching bill-to master ID resolved for these four records. Stop coordinates remain unverified.'
}
receipt['pendingClarification'] = 'Parker House PRO 28979391 held, no order saved. Source shows Ontario CA and Alexandria IN in shipper block; user will confirm pickup address.'
receipt_path.write_text(json.dumps(receipt, indent=2) + '\n', encoding='utf-8')
print('PASS: four distinct Nova orders, references/totals/status/terminal and pickup-delivery direction verified; Parker House absent. Receipt updated.')
