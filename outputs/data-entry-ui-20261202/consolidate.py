from pathlib import Path
root=Path('D:/Development/Aurora/src/Aurora.Client/Pages/Orders')
original=(root/'OrderDocumentImportDialog.razor').read_text(encoding='utf-8')
css=(root/'OrderDocumentImportDialog.razor.css').read_text(encoding='utf-8')
freight=(root/'FreightOpsDocumentImport.razor').read_text(encoding='utf-8')
upload=original[original.index('<section class="import-entry"'):original.index('<section class="import-history"')]
upload=upload.replace('!_review && _error is not null','Error is not null').replace('@_error','@Error')
upload=upload.replace('@(_busy || _review)','@Disabled').replace('_fileVersion','FileVersion').replace('_file','File').replace('_text','Text').replace('OnChange="SelectFile"','OnChange="OnFileSelected"').replace('@onclick="ClearFile"','@onclick="OnClearFile"').replace('@onclick="ClearText"','@onclick="OnClearText"').replace('@onclick="Convert"','@onclick="OnConvert"')
upload=upload.replace('@bind="Text" @bind:event="oninput"','value="@Text" @oninput="e=>TextChanged.InvokeAsync(e.Value?.ToString()??string.Empty)"')
upload=upload.replace('_busy && !_review','Busy').replace('_busy','Busy').replace('_progress','Progress')
upload=upload.replace('accept=".pdf,.csv,.tsv,.txt,.xlsx,.docx,.tif,.tiff,.jpeg,.jpg,.png,.webp,.gif,.bmp"','accept="@Accept"')
upload=upload.replace('PDF, Word, Excel, CSV, text, or images &middot; Up to 10 MB','@Formats &middot; Up to 10 MB')
upload=upload.replace(' <fieldset disabled=', ' @if(Message is not null){<p class="import-success" role="status">@Message</p>}\n <fieldset disabled=',1)
upload=upload.replace('   <div class="import-action-status" role="status">','   <div class="import-action-information">\n   <div class="import-action-status" role="status">')
upload=upload.replace('   <button class="primary-button import-convert"','   @if(Destination is not null){<p class="import-destination">Orders will be created in <strong>@Destination</strong>.</p>}\n   </div>\n   <button class="primary-button import-convert"')
upload+='''@code {
 [Parameter] public IBrowserFile? File {get;set;}
 [Parameter] public int FileVersion {get;set;}
 [Parameter] public string Text {get;set;}="";
 [Parameter] public EventCallback<string> TextChanged {get;set;}
 [Parameter] public bool Disabled {get;set;}
 [Parameter] public bool Busy {get;set;}
 [Parameter] public bool CanConvert {get;set;}
 [Parameter] public string? Progress {get;set;}
 [Parameter] public string? Error {get;set;}
 [Parameter] public string? Message {get;set;}
 [Parameter] public string? Destination {get;set;}
 [Parameter] public string Accept {get;set;}=".pdf,.csv,.tsv,.txt,.xlsx,.docx,.tif,.tiff,.jpeg,.jpg,.png,.webp,.gif,.bmp";
 [Parameter] public string Formats {get;set;}="PDF, Word, Excel, CSV, text, or images";
 [Parameter] public EventCallback<InputFileChangeEventArgs> OnFileSelected {get;set;}
 [Parameter] public EventCallback OnClearFile {get;set;}
 [Parameter] public EventCallback OnClearText {get;set;}
 [Parameter] public EventCallback OnConvert {get;set;}
 static string FileSize(long size)=>size>=1024*1024?$"{size/(1024d*1024):0.0} MB":$"{Math.Max(1,Math.Ceiling(size/1024d)):0} KB";
}
'''
history=original[original.index('<section class="import-history"'):original.index('@if(_review && _reviewHidden)')]
history=history.replace('_historyLoading','Loading').replace('_historyError','Error').replace('_history','Items').replace('_busy','Busy').replace('@onclick="LoadHistory"','@onclick="OnRefresh"')
history+='''@code {
 [Parameter] public IReadOnlyList<OrderImportHistory> Items {get;set;}=[];
 [Parameter] public bool Loading {get;set;}
 [Parameter] public bool Busy {get;set;}
 [Parameter] public string? Error {get;set;}
 [Parameter] public EventCallback OnRefresh {get;set;}
 static string HistoryClass(string status)=>status switch {"Orders created"=>"is-created","Failed" or "Interrupted"=>"is-failed","Converting"=>"is-converting",_=>"is-converted"};
}
'''
responsive='@media(max-width:800px) { .import-panels { grid-template-columns:1fr; gap:16px; } .import-entry { padding:16px 16px 0; } .import-action-bar { align-items:stretch; flex-direction:column; } .import-convert { justify-content:center; } }'
upload_css=css[:css.index('.import-history {')]+responsive+'\n.import-destination {margin:5px 0 0;font-size:12px;color:#65768b;}\n.import-success{padding:12px 16px;margin:0 0 12px;border:1px solid #cbded7;border-radius:6px;background:#f5faf7;color:#21493a}\n'
history_css='.import-history h2 {font-size:16px;font-weight:650;margin:0;color:#213b5a;}\n'+css[css.index('.import-history {'):css.index('.import-order {')].replace(responsive,'')
native_css='.import-source-hint {color:#6c7c90;font-size:12px;margin:12px 0 0;}\n'+css[css.index('.import-order {'):]
for name,data in [('DocumentImportInput.razor',upload),('DocumentImportInput.razor.css',upload_css),('DocumentImportHistory.razor',history),('DocumentImportHistory.razor.css',history_css),('OrderDocumentImportDialog.razor.css',native_css)]:
 (root/name).write_text(data,encoding='utf-8')

common='''<DocumentImportInput File="_file" FileVersion="_fileVersion" @bind-Text="_text"
 Disabled="@(EntryBusy || EntryReview)" Busy="@(EntryBusy && !EntryReview)" CanConvert="CanConvert"
 Progress="@(FreightOpsWorkspace ? _freightOpsReview?.Progress : _progress)"
 Error="@(EntryReview ? null : _error ?? _freightOpsReview?.Error)" Message="@_freightOpsReview?.Message"
 Destination="@(FreightOpsWorkspace ? "FreightOps" : null)"
 Accept="@(FreightOpsWorkspace ? ".pdf,.docx,.xlsx,.csv,.txt" : ".pdf,.csv,.tsv,.txt,.xlsx,.docx,.tif,.tiff,.jpeg,.jpg,.png,.webp,.gif,.bmp")"
 Formats="@(FreightOpsWorkspace ? "PDF, Word, Excel, CSV or text" : "PDF, Word, Excel, CSV, text, or images")"
 OnFileSelected="SelectFile" OnClearFile="ClearFile" OnClearText="ClearText" OnConvert="Convert" />
<DocumentImportHistory Items="_history" Loading="_historyLoading" Busy="EntryBusy" Error="_historyError" OnRefresh="LoadHistory" />
@if(FreightOpsWorkspace){<FreightOpsDocumentReview @ref="_freightOpsReview" OnChanged="FreightOpsChanged" OnCreatedAll="FreightOpsCreated" />}
'''
original=original[:original.index('<section class="import-entry"')]+common+original[original.index('@if(_review && _reviewHidden)'):]
original=original.replace('  if(ImportBatch is null)await ResumePdf();','  if(!FreightOpsWorkspace && ImportBatch is null)await ResumePdf();')
original=original.replace(' protected override async Task OnParametersSetAsync()\n {',' protected override async Task OnParametersSetAsync()\n {\n  if(FreightOpsWorkspace)return;')
original=original.replace('  if(_busy || !CanConvert)return;','  if(EntryBusy || EntryReview || !CanConvert)return;\n  if(FreightOpsWorkspace){_error=null;await _freightOpsReview!.ConvertDocument(_file,_text);return;}')
original=original.replace(' void ClearText(){_text="";_error=null;}',' void ClearText(){_text="";_error=null;_freightOpsReview?.ClearNotice();}')
original=original.replace(' void ClearFile(){_file=null;_fileVersion++;_error=null;}',' void ClearFile(){_file=null;_fileVersion++;_error=null;_freightOpsReview?.ClearNotice();}')
original=original.replace(' [Parameter] public bool NativeWorkspace {get;set;}',''' [Parameter] public bool FreightOpsWorkspace {get;set;}
 FreightOpsDocumentReview? _freightOpsReview;
 bool EntryBusy=>_busy || _freightOpsReview?.Busy==true;
 bool EntryReview=>_review || _freightOpsReview?.IsOpen==true;
 async Task FreightOpsChanged(){if(_freightOpsReview?.Busy!=true)await LoadHistory();}
 async Task FreightOpsCreated(){_file=null;_fileVersion++;_text="";await OnCreated.InvokeAsync();}
 [Parameter] public bool NativeWorkspace {get;set;}''')
original='\n'.join(line for line in original.split('\n') if not line.startswith((' static string FileSize(', ' static string HistoryClass(')))
(root/'OrderDocumentImportDialog.razor').write_text(original,encoding='utf-8')

review='@inject IHttpClientFactory Clients\n'+freight[freight.index('@if(_batch is not null)'):freight.index('<section class="planning-card import-history">')]+freight[freight.index('@code {'):]
review=review.replace(' IBrowserFile? _file;\n','').replace(' string _text="",_progress="";',' string _progress="";').replace(' string? _error,_message,_historyError;',' string? _error,_message;').replace(' int _fileVersion,_index;',' int _index;').replace(' List<OrderImportHistory> _history=[];\n','')
start=review.index(' protected override Task OnInitializedAsync()=>History();');end=review.index(' HttpClient Client()',start)
review=review[:start]+''' [Parameter] public EventCallback OnChanged {get;set;}
 [Parameter] public EventCallback OnCreatedAll {get;set;}
 public bool IsOpen=>_batch is not null;
 public bool Busy=>_busy;
 public string Progress=>_progress;
 public string? Error=>_error;
 public string? Message=>_message;
 public void ClearNotice(){_error=_message=null;}
'''+review[end:]
review=review.replace(' async Task Convert()',' public async Task ConvertDocument(IBrowserFile? file,string text)')
review=review.replace('var text=System.Text.Encoding.UTF8.GetBytes(_text);','var bytes=System.Text.Encoding.UTF8.GetBytes(text);').replace('text.Length','bytes.Length').replace('_file','file').replace('new MemoryStream(text)','new MemoryStream(bytes)')
review=review.replace('_progress="Converting your document through FreightOps...";','_progress="Converting your document through FreightOps...";\n  await OnChanged.InvokeAsync();')
review=review.replace('_progress="Looking up FreightOps accounts...";\n   foreach','_progress="Looking up FreightOps accounts...";\n   await OnChanged.InvokeAsync();\n   foreach')
review=review.replace('finally{_busy=false;await History();}','finally{_busy=false;await OnChanged.InvokeAsync();StateHasChanged();}')
review=review.replace('if(_rows.Count==0){_batch=null;ClearFile();_text="";}','if(_rows.Count==0){_batch=null;await OnCreatedAll.InvokeAsync();}')
review=review.replace(' Task CloseReview(){if(!_busy){_batch=null;_rows.Clear();_error=null;}return Task.CompletedTask;}',' async Task CloseReview(){if(!_busy){_batch=null;_rows.Clear();_error=null;await OnChanged.InvokeAsync();}}')
review='\n'.join(line for line in review.split('\n') if not line.startswith(' async Task History()'))
(root/'FreightOpsDocumentReview.razor').write_text(review,encoding='utf-8')
freight_css=(root/'FreightOpsDocumentImport.razor.css').read_text()
freight_css=freight_css[freight_css.index('.freight-line-scroll'):].replace('@media(max-width:700px){.input-panels{grid-template-columns:1fr}.review-pager{flex-wrap:wrap}}','@media(max-width:700px){.review-pager{flex-wrap:wrap}}')
(root/'FreightOpsDocumentReview.razor.css').write_text(freight_css,encoding='utf-8')
# Remove the rejected standalone screen. The remaining component renders only provider-specific review.
(root/'FreightOpsDocumentImport.razor').unlink();(root/'FreightOpsDocumentImport.razor.css').unlink()
page=root.parent/'Navigation/DataEntry.razor';data=page.read_text(encoding='utf-8')
data=data.replace('''        else if (_freightOps)
        {
            <FreightOpsDocumentImport />
        }
''','')
data=data.replace('<OrderDocumentImportDialog Terminals=', '<OrderDocumentImportDialog FreightOpsWorkspace="_freightOps" Terminals=')
page.write_text(data,encoding='utf-8')
print('Removed standalone FreightOps screen; all destinations now use the existing Data Entry screen and shared input/history.')
