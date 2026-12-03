from pathlib import Path
import shutil
root=Path('D:/Development/Aurora');base=Path(__file__).resolve().parent;stage=base/'source'
shutil.copytree(root/'outputs/release-20261202-tenant-tabs-1/source/src',stage/'src',ignore=shutil.ignore_patterns('bin','obj','.vs','node_modules'))
paths=['src/Aurora.Api/Program.cs','src/Aurora.Api/Features/Auth/NovaUserConnections.cs','src/Aurora.Api/Features/Auth/TenantSettingsService.cs',
 'src/Aurora.Api/Features/Routing/FreightOpsDocumentEndpoints.cs','src/Aurora.Api/Features/Routing/FreightOpsDocumentGateway.cs','src/Aurora.Api/Features/Routing/DocumentDestinationGuard.cs',
 'src/Aurora.Client/Pages/Navigation/DataEntry.razor','src/Aurora.Client/Pages/Admin/SettingsWindow.razor',
 'src/Aurora.Client/Pages/Orders/FreightOpsDocumentImport.razor','src/Aurora.Client/Pages/Orders/FreightOpsDocumentImport.razor.css','src/Aurora.Client/Pages/Orders/FreightOpsPartyEditor.razor',
 'src/Aurora.Contracts/TenantSettings.cs','src/Aurora.Contracts/FreightOpsDocuments.cs','src/Aurora.Migrations/Scripts/0077_freightops_document_import.sql']
for name in paths:shutil.copyfile(root/name,stage/name)
print('Isolated previous release plus '+str(len(paths))+' Data Entry source files; other working-tree changes excluded.')
