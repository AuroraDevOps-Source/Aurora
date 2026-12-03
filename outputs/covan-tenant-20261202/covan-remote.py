import argparse
from pathlib import Path
import paramiko
import sys

p=argparse.ArgumentParser();p.add_argument('--script');p.add_argument('--put',nargs=2);args=p.parse_args()
profile=Path('C:/Users/Bryan')
client=paramiko.SSHClient();client.load_host_keys(str(profile/'.ssh/known_hosts_freightops'))
client.set_missing_host_key_policy(paramiko.RejectPolicy())
client.connect('172.23.0.12',port=61223,username='root',key_filename=str(profile/'.ssh/id_ed25519_freightops_publish'),look_for_keys=False,allow_agent=False,timeout=15)
try:
 if args.put:
  with client.open_sftp() as sftp:sftp.put(*args.put)
  print('Uploaded '+args.put[1])
 else:
  i,o,e=client.exec_command('python3 -',timeout=600)
  i.write(Path(args.script).read_text(encoding='utf-8-sig'));i.channel.shutdown_write()
  sys.stdout.buffer.write(o.read());sys.stderr.buffer.write(e.read());raise SystemExit(o.channel.recv_exit_status())
finally:client.close()
