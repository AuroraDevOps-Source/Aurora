from pathlib import Path
import shutil,subprocess
root=Path('D:/Development/Aurora')
base=Path(__file__).resolve().parent
stage=base/'source'
stage.mkdir(exist_ok=False)
shutil.copytree(root/'src',stage/'src',ignore=shutil.ignore_patterns('bin','obj','.vs','node_modules'))
# Keep the unfinished document-conversion work in the working tree; this release fixes tabs only.
for name in ('src/Aurora.Api/Program.cs','src/Aurora.Api/Features/Auth/TenantSettingsService.cs',
 'src/Aurora.Api/Features/Auth/NovaUserConnections.cs','src/Aurora.Client/Pages/Navigation/DataEntry.razor',
 'src/Aurora.Contracts/TenantSettings.cs'):
 (stage/name).write_bytes(subprocess.check_output(['git','show','HEAD:'+name],cwd=root))
for name in ('src/Aurora.Api/Features/Routing/FreightOpsDocumentGateway.cs',
 'src/Aurora.Api/Features/Routing/FreightOpsDocumentEndpoints.cs','src/Aurora.Api/Features/Routing/DocumentDestinationGuard.cs',
 'src/Aurora.Contracts/FreightOpsDocuments.cs','src/Aurora.Client/Pages/Orders/FreightOpsDocumentImport.razor',
 'src/Aurora.Client/Pages/Orders/FreightOpsDocumentImport.razor.css','src/Aurora.Client/Pages/Orders/FreightOpsPartyEditor.razor',
 'src/Aurora.Migrations/Scripts/0077_freightops_document_import.sql'):
 (stage/name).unlink()
settings=stage/'src/Aurora.Client/Pages/Admin/SettingsWindow.razor'
data=settings.read_bytes();lines=data.splitlines(keepends=True)
data=b''.join(line for line in lines if b'settings.FreightOps.UseForDataEntry' not in line)
settings.write_bytes(data)
print('Prepared isolated tenant-tab source; unfinished conversion changes retained only in working tree.')
