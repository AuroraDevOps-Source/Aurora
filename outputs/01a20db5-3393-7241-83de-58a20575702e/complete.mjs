import fs from 'node:fs/promises';
import {SpreadsheetFile,FileBlob} from '@oai/artifact-tool';
const root='D:/Development/Aurora/outputs/01a20db5-3393-7241-83de-58a20575702e/';
const responses=JSON.parse(await fs.readFile(root+'all-engine-raw-results.json','utf8'));
if(responses.length!==300)throw Error('Expected 300 completed provider results');
const by=new Map(responses.map(r=>[r.provider+':'+r.sample_id,r]));if(by.size!==300)throw Error('Duplicate responses');
const wb=await SpreadsheetFile.importXlsx(await FileBlob.load(root+'LykesTest-Geocoding-Comparison.xlsx'));
const s=wb.worksheets.getItem('PTV comparison'),before=s.getRange('A12:AA112').values;
const ids=s.getRange('A13:A112').values.flat();
const confidence={1:'Very High',2:'Good',3:'Uncertain',4:'Failed'};
const coord=(lat,lon)=>lat==null||lon==null?'Coordinates not returned':`${Number(lat).toFixed(6)}, ${Number(lon).toFixed(6)}`;
function describe(provider,id){
 const r=by.get(provider+':'+id);if(!r)throw Error('Missing result '+id);const d=r.response??{};
 if(r.error)return `API error (HTTP ${r.http_status??'unknown'})\n${r.error}`;
 if(provider==='MapBox'){
  const f=d.features?.[0];if(!f)return 'No match returned';const p=f.properties??{},c=p.coordinates??{};
  return `${p.full_address??[p.name,p.place_formatted].filter(Boolean).join(', ')}\nConfidence: ${p.match_code?.confidence??'not supplied'} | ${p.feature_type??''} | ${c.accuracy??'precision not supplied'}\n${coord(c.latitude??f.geometry?.coordinates?.[1],c.longitude??f.geometry?.coordinates?.[0])}\n${d.features.length} candidate(s)${p.context?.secondary_address?.extrapolated?' | Unit extrapolated':''}`;
 }
 if(provider==='Google'){
  const f=d.results?.[0];if(!f)return `${d.status??'No match'}\n${d.error_message??''}`;
  return `${f.formatted_address}\n${f.geometry?.location_type??'Precision not supplied'} | Partial match: ${f.partial_match?'Yes':'No'}\n${coord(f.geometry?.location?.lat,f.geometry?.location?.lng)}\n${d.results.length} candidate(s) | ${(f.types??[]).join(', ')}`;
 }
 const f=d.Locations?.[0];if(!f)return `No match returned\nConfidence: ${confidence[d.QueryConfidence]??'not supplied'} (${d.QueryConfidence??'n/a'})\n0 candidates | API status: ${d.ErrString??'unknown'} (Err ${d.Err??''})`;
 return `${f.ShortString??Object.values(f.Address??{}).filter(Boolean).join(', ')}\nConfidence: ${confidence[d.QueryConfidence]??'not supplied'} (${d.QueryConfidence??'n/a'}) | Result type: ${f.ResultType??'n/a'}\n${coord(f.Coords?.Lat,f.Coords?.Lon)}\n${d.Locations.length} candidate(s)${d.TopScore!=null?' | Top score: '+d.TopScore:''}`;
}
s.getRange('AB13:AD112').values=ids.map(id=>['MapBox','Google','PCMiler'].map(p=>describe(p,id)));
s.getRange('AB13:AD112').format={fill:'#F2F5F9',font:{name:'Arial',size:10,color:'#243348'},wrapText:true,verticalAlignment:'center'};
s.getRange('AB12:AD112').format.columnWidth=75;s.getRange('A13:AD112').format.rowHeight=94;
s.getRange('D7').values=[['All 100 addresses tested against PTV, Mapbox, Google and PC*Miler. Same exact query strings; first candidate shown.']];
s.getRange('D10').values=[['Provider confidence scales differ. Google reports precision and partial-match status rather than a numeric confidence score.']];
s.getRange('AB2').values=[['Live engine comparison — November 24, 2026']];s.getRange('AB2').format.font={name:'Arial',size:14,bold:true};
s.getRange('AB4:AD8').values=[['Mapbox v6 forward','Google Geocoding v3','PC*Miler Single Search (NA)'],['permanent=true, autocomplete=false, limit=5','No country restriction added','include=Meta, country=US'],['Confidence is vendor-reported','Partial match can indicate changed input','Confidence 1 Very High; 2 Good; 3 Uncertain; 4 Failed'],['https://docs.mapbox.com/api/search/geocoding/','https://developers.google.com/maps/documentation/geocoding/requests-geocoding','https://developer.trimblemaps.com/restful-apis/appendix/glossary/'],['Returned points are not verified truck entrances.','No independent accuracy benchmark has been established.','Result type is retained as the API numeric code.']];
s.getRange('AB4:AD8').format={font:{name:'Arial',size:10,color:'#526277'},wrapText:true,rowHeight:30};s.getRange('AB4:AD4').format.font={bold:true};
wb.recalculate();
if(JSON.stringify(before)!==JSON.stringify(s.getRange('A12:AA112').values))throw Error('Original PTV data changed');
console.log((await wb.inspect({kind:'table',range:'PTV comparison!AB12:AD14',include:'values',tableMaxRows:3,tableMaxCols:3,tableMaxCellChars:100})).ndjson);
console.log((await wb.inspect({kind:'match',searchTerm:'#REF!|#DIV/0!|#VALUE!|#NAME\\?|#NUM!',options:{useRegex:true,maxResults:10}})).ndjson);
const preview=await wb.render({sheetName:s.name,range:'AB12:AD17',scale:1.1,format:'png'});await fs.writeFile(root+'completed-engine-preview.png',new Uint8Array(await preview.arrayBuffer()));
await (await SpreadsheetFile.exportXlsx(wb)).save(root+'LykesTest-Geocoding-Comparison-Completed.xlsx');
await fs.copyFile(root+'LykesTest-Geocoding-Comparison-Completed.xlsx','C:/Users/Bryan/Desktop/LykesTest-Geocoding-Comparison.xlsx');
console.log('Saved Desktop workbook with 100 original PTV records and 300 new results.');
