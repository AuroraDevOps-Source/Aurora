from pathlib import Path
import subprocess
from pypdf import PdfReader, PdfWriter

root = Path(__file__).parent
guidance = root / 'shared-guidance.txt'
text = guidance.read_text(encoding='utf-8')
addition = '- Identify parties by their printed vertical panel labels: the LEFT panel is CONSIGNEE (delivery); the RIGHT panel is SHIPPER (pickup). Preserve that direction regardless of collect/prepaid terms or which party pays the bill. Each small account number at a panel edge belongs to the party in that same panel. Never reverse shipper and consignee based on the BILL TO block.\n'
assert addition not in text
text = text.rstrip() + '\n' + addition
ssh = ['ssh', '-i', 'C:/Users/Bryan/.ssh/id_ed25519_freightops_publish', '-o', 'UserKnownHostsFile=C:/Users/Bryan/.ssh/known_hosts_freightops', '-o', 'StrictHostKeyChecking=yes', '-o', 'BatchMode=yes', '-p', '61223', 'root@172.23.0.13']
sql = "UPDATE tenant_settings SET document_extraction_instructions='" + text.replace("'", "''") + "', revision=revision+1 WHERE tenant_id='59bd6e9d-0f28-4a9a-9667-65f4c8b5fea0' AND revision=3 RETURNING revision;"
r = subprocess.run(ssh + ['docker exec -i aurora-auth-db psql -XqAt -U postgres -d aurora -v ON_ERROR_STOP=1'], input=sql, text=True, capture_output=True, check=True)
assert r.stdout.strip() == '4', r.stdout
guidance.write_text(text, encoding='utf-8')
reader = PdfReader('C:/Users/Bryan/Desktop/New folder (7)/2004, Best Chair, NC.pdf')
writer = PdfWriter()
for page in reader.pages[:2]:
    writer.add_page(page)
target = root / 'Murrows - Best Chair validation.pdf'
writer.write(target)
print('Shared instructions revision 4 saved; two original Best Chair pages prepared.')
