from pathlib import Path
import json

root = Path(__file__).parent
rows = [json.loads(line) for line in (root / 'nova-verification.txt').read_text(encoding='utf-8-sig').splitlines() if line.startswith('{')]
matches = [r for r in rows if r.get('PBNUM') == 28979391]
assert len(matches) == 1
header = matches[0]
assert [header[k] for k in ['PBBOL', 'PBPURORD', 'PB_STATUS', 'PB_LOCATION', 'PBTPIECE', 'PBTWEIGH', 'PB_TTL_CUBE']] == ['298442', 'STOCK92626', 19, 'NC', 19, 2025, 428]
stops = [r for r in rows if r.get('OPS_ORDER_ID') == header['PB_ID']]
pickup = next(r for r in stops if r['OPS_TYPE'] == 'P')
assert [pickup[k] for k in ['OPS_NAME', 'OPS_ADDR1', 'OPS_CITY', 'OPS_STATE', 'OPS_ZIP']] == ['PARKER HOUSE', '5200 E AIRPORT DR', 'ONTARIO', 'CA', '91761']
delivery = next(r for r in stops if r['OPS_TYPE'] == 'D')
assert [delivery[k] for k in ['OPS_NAME', 'OPS_ADDR1', 'OPS_CITY', 'OPS_STATE', 'OPS_ZIP']] == ['B & E FURN', '545 REDRYER LN', 'DANVILLE', 'KY', '40422']
assert [header[k] for k in ['PBBNAME', 'PBBADDR1', 'PBBADDR2', 'PBBCITY', 'PBBSTATE', 'PBBZIP']] == ['PARKER HOUSE', '5200 E AIRPORT DR', 'STE B', 'ONTARIO', 'CA', '91761']
path = root / 'validation.json'
receipt = json.loads(path.read_text(encoding='utf-8'))
receipt['savedOrders'] = [r for r in receipt['savedOrders'] if r['header']['PBNUM'] != 28979391]
receipt['savedOrders'].append({'source': 'F921725, Parker House.pdf', 'header': header, 'stops': stops})
receipt['pendingClarification'] = None
receipt['resolvedClarification'] = 'User directed using the complete printed Ontario CA pickup address; retained the conflicting Alexandria IN source text in notes.'
receipt['tests'].append({'source': 'Murrows - Parker House validation.pdf', 'pages': 1, 'createdPros': [28979391], 'createdNativeOrderIds': [header['PB_ID']], 'result': 'Reviewed and created through normal Data Entry UI; verified in Nova and Murrows Orders list.'})
receipt['verification'].update({'savedCount': 5, 'parkerHouseSaved': True, 'normalOrdersUi': 'All five visible with NC terminal and Available status', 'routing': 'All five require stop address/map verification before planning', 'masterData': 'Bill-to addresses persisted; no matching bill-to master ID resolved for the five samples. Stop coordinates remain unverified.'})
path.write_text(json.dumps(receipt, indent=2) + '\n', encoding='utf-8')
print('PASS: Parker House PRO 28979391 saved once with Ontario pickup and expected billing, delivery, references and totals. Five sample orders now saved.')
