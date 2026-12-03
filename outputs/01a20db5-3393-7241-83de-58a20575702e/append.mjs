import fs from 'node:fs/promises';
import {SpreadsheetFile,FileBlob} from '@oai/artifact-tool';
const root='D:/Development/Aurora/outputs/01a20db5-3393-7241-83de-58a20575702e/';
const wb=await SpreadsheetFile.importXlsx(await FileBlob.load('C:/Users/Bryan/Desktop/LykesTest-Geocoding-Comparison.xlsx'));
const s=wb.worksheets.getItem('Address comparison');
const before=await wb.render({sheetName:s.name,range:'A99:I101',scale:1,format:'png'});await fs.writeFile(root+'before-additions.png',new Uint8Array(await before.arrayBuffer()));
console.log((await wb.inspect({kind:'table',range:'Address comparison!A1:I2',tableMaxRows:2,tableMaxCols:9,tableMaxCellChars:40})).ndjson);
const original=s.getRange('A1:I101').values;
const pResults=JSON.parse((await fs.readFile(root+'extra-ptv-results.json','utf8')).replace(/^\uFEFF/,''));
const oResults=JSON.parse(await fs.readFile(root+'extra-other-results.json','utf8'));
const by=new Map(oResults.map(r=>[r.provider+':'+r.sample_id,r.response]));
const chosen=[30,3,15,17,19,21,32,1,23,31,7,9].map(n=>'EXTRA-'+String(n).padStart(3,'0'));
const coords=(a,b)=>a==null||b==null?'Coordinates not returned':`Lat: ${Number(a).toFixed(6)}  Lon: ${Number(b).toFixed(6)}`;
const labels={1:'1 — Very High',2:'2 — Good',3:'3 — Uncertain',4:'4 — Failed'};
const selected=chosen.map(id=>pResults.find(r=>r.sample_id===id));
const rows=selected.map(r=>{
 const p=r.response?.locations?.[0],mb=by.get('MapBox:'+r.sample_id),mf=mb.features?.[0],m=mf?.properties,mc=m?.coordinates;
 const gg=by.get('Google:'+r.sample_id),g=gg.results?.[0],cc=by.get('PCMiler:'+r.sample_id),c=cc.Locations?.[0];
 return [r.query,p?`${p.formattedAddress}\n${coords(p.referencePosition?.latitude,p.referencePosition?.longitude)}\n${p.locationType}`:'No match',p?.quality?.totalScore??'No match',
 m?`${m.full_address??[m.name,m.place_formatted].filter(Boolean).join(', ')}\n${coords(mc?.latitude??mf.geometry?.coordinates?.[1],mc?.longitude??mf.geometry?.coordinates?.[0])}\n${m.feature_type}`:'No match',m?.match_code?.confidence??`Not supplied${m?.feature_type?' ('+m.feature_type+')':''}`,
 g?`${g.formatted_address}\n${coords(g.geometry?.location?.lat,g.geometry?.location?.lng)}`:'No match',g?`${g.geometry?.location_type??'Not supplied'}\nPartial match: ${g.partial_match?'Yes':'No'}`:gg.status??'No match',
 c?`${c.ShortString}\n${coords(c.Coords?.Lat,c.Coords?.Lon)}`:'No match',labels[cc.QueryConfidence]??'Not supplied'];
});
if(new Set([...original.slice(1).map(r=>r[0]),...rows.map(r=>r[0])]).size!==112)throw Error('Duplicate addresses');
s.tables.items[0].rows.add(null,rows);
s.getRange('A102:I113').format={font:{name:'Arial',size:11,color:'#243348'},verticalAlignment:'center',wrapText:true,rowHeight:92};
s.getRange('A102:A113').format.fill='#E9E2F4';
s.getRange('C102:C113').setNumberFormat('0');
s.getRange('C102:C113').conditionalFormats.add('cellIs',{operator:'lessThan',formula:90,format:{fill:'#FFF0C2'}});
s.getRange('A102:I113').conditionalFormats.add('containsText',{text:'No match',format:{fill:'#FBD9D9',font:{color:'#8C2222',bold:true}}});
wb.recalculate();
if(JSON.stringify(original)!==JSON.stringify(s.getRange('A1:I101').values))throw Error('Original 100 rows changed');
if(s.getRange('A102:I113').values.length!==12)throw Error('Missing additions');
console.log((await wb.inspect({kind:'match',searchTerm:'#REF!|#DIV/0!|#VALUE!|#NAME\\?|#NUM!',options:{useRegex:true,maxResults:10}})).ndjson);
const final=await wb.render({sheetName:s.name,range:'A102:I105',scale:1,format:'png'});await fs.writeFile(root+'added-hard-cases.png',new Uint8Array(await final.arrayBuffer()));
await fs.writeFile(root+'selected-extra-cases.json',JSON.stringify(selected.map((r,i)=>({id:r.sample_id,excel_row:102+i,query:r.query})),null,2));
await (await SpreadsheetFile.exportXlsx(wb)).save(root+'LykesTest-Geocoding-Comparison-112.xlsx');
await fs.copyFile(root+'LykesTest-Geocoding-Comparison-112.xlsx','C:/Users/Bryan/Desktop/LykesTest-Geocoding-Comparison.xlsx');
console.log('Updated Desktop: 112 addresses. Added rows 102–113. Original 100 preserved.');
