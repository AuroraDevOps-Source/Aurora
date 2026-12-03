import fs from 'node:fs/promises';
import {Workbook,SpreadsheetFile} from '@oai/artifact-tool';
const root='D:/Development/Aurora/outputs/01a20db5-3393-7241-83de-58a20575702e/';
const ptv=JSON.parse((await fs.readFile(root+'ptv-raw-results.json','utf8')).replace(/^\uFEFF/,''));
const other=JSON.parse(await fs.readFile(root+'all-engine-raw-results.json','utf8'));
const by=new Map(other.map(r=>[r.provider+':'+r.sample_id,r]));
const coords=(a,b)=>a==null||b==null?'Coordinates not returned':`Lat: ${Number(a).toFixed(6)}  Lon: ${Number(b).toFixed(6)}`;
const pcLabels={1:'1 — Very High',2:'2 — Good',3:'3 — Uncertain',4:'4 — Failed'};
const rows=ptv.results.map(r=>{
 const p=r.response?.locations?.[0];
 const mb=by.get('MapBox:'+r.sample_id).response, mf=mb.features?.[0],m=mf?.properties,mc=m?.coordinates;
 const gg=by.get('Google:'+r.sample_id).response,g=gg.results?.[0];
 const cc=by.get('PCMiler:'+r.sample_id).response,c=cc.Locations?.[0];
 return [r.query,p?`${p.formattedAddress}\n${coords(p.referencePosition?.latitude,p.referencePosition?.longitude)}`:'No match',p?.quality?.totalScore??'Not supplied',
 m?`${m.full_address??[m.name,m.place_formatted].filter(Boolean).join(', ')}\n${coords(mc?.latitude??mf.geometry?.coordinates?.[1],mc?.longitude??mf.geometry?.coordinates?.[0])}`:'No match',m?.match_code?.confidence??`Not supplied${m?.feature_type?' ('+m.feature_type+')':''}`,
 g?`${g.formatted_address}\n${coords(g.geometry?.location?.lat,g.geometry?.location?.lng)}`:'No match',g?`${g.geometry?.location_type??'Not supplied'}\nPartial match: ${g.partial_match?'Yes':'No'}`:gg.status??'No match',
 c?`${c.ShortString}\n${coords(c.Coords?.Lat,c.Coords?.Lon)}`:'No match',pcLabels[cc.QueryConfidence]??'Not supplied'];
});
if(rows.length!==100||by.size!==300)throw Error('Incomplete records');
const wb=Workbook.create(),s=wb.worksheets.add('Address comparison');s.showGridLines=false;
const headers=['Original Address','PTV Address + Coordinates','PTV Score (0–100)','Mapbox Address + Coordinates','Mapbox Confidence','Google Address + Coordinates','Google Precision (no score)','PC*Miler Address + Coordinates','PC*Miler Confidence (1 = highest)'];
s.getRange('A1:I1').values=[headers];s.getRange('A2:I101').values=rows;
s.getRange('A1:I101').format={font:{name:'Arial',size:11,color:'#243348'},verticalAlignment:'center',wrapText:true};
s.tables.add('A1:I101',true,'GeocodingComparison');
s.getRange('A1:I1').format={fill:'#233B59',font:{name:'Arial',size:11,bold:true,color:'#FFFFFF'},rowHeight:44,horizontalAlignment:'center',wrapText:true};
for(const col of ['A','B','D','F','H'])s.getRange(`${col}1:${col}101`).format.columnWidth=53;
for(const col of ['C','E','G','I'])s.getRange(`${col}1:${col}101`).format.columnWidth=24;
s.getRange('A2:I101').format.rowHeight=76;s.getRange('C2:C101').setNumberFormat('0');
s.getRange('C2:C101').conditionalFormats.add('cellIs',{operator:'lessThan',formula:90,format:{fill:'#FFF0C2'}});
s.freezePanes.freezeRows(1);s.freezePanes.freezeColumns(1);
wb.recalculate();
console.log((await wb.inspect({kind:'table',range:'Address comparison!A1:I3',tableMaxRows:3,tableMaxCols:9,tableMaxCellChars:95})).ndjson);
const preview=await wb.render({sheetName:s.name,range:'A1:I5',scale:1,format:'png'});await fs.writeFile(root+'simplified-preview.png',new Uint8Array(await preview.arrayBuffer()));
await (await SpreadsheetFile.exportXlsx(wb)).save(root+'LykesTest-Geocoding-Comparison-Simple.xlsx');
await fs.copyFile(root+'LykesTest-Geocoding-Comparison-Simple.xlsx','C:/Users/Bryan/Desktop/LykesTest-Geocoding-Comparison.xlsx');
console.log('Saved 100 rows and 9 requested columns to Desktop.');
