from pathlib import Path
import shutil
root=Path('D:/Development/Aurora');base=Path(__file__).resolve().parent;stage=base/'source'
shutil.copytree(root/'outputs/release-20261202-covan-data-entry-1/source/src',stage/'src',ignore=shutil.ignore_patterns('bin','obj','.vs','node_modules'))
names=['Pages/Navigation/DataEntry.razor','Pages/Orders/OrderDocumentImportDialog.razor','Pages/Orders/OrderDocumentImportDialog.razor.css',
 'Pages/Orders/DocumentImportInput.razor','Pages/Orders/DocumentImportInput.razor.css','Pages/Orders/DocumentImportHistory.razor','Pages/Orders/DocumentImportHistory.razor.css',
 'Pages/Orders/FreightOpsDocumentReview.razor','Pages/Orders/FreightOpsDocumentReview.razor.css']
for name in names:shutil.copyfile(root/'src/Aurora.Client'/name,stage/'src/Aurora.Client'/name)
for name in ('FreightOpsDocumentImport.razor','FreightOpsDocumentImport.razor.css'):(stage/'src/Aurora.Client/Pages/Orders'/name).unlink()
print('Prepared web-only shared Data Entry release; standalone screen removed.')
