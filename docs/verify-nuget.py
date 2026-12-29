from pathlib import Path
import re, hashlib, io, zipfile, urllib.request, xml.etree.ElementTree as E
from concurrent.futures import ThreadPoolExecutor
build=Path('build.ps1').read_text('utf-8-sig')
paths=dict(re.findall(r'^\$(\w+)\s*= "\$pkg\\([^"]+)"',build,re.M))
def audit(group):
 name,files=group
 root=Path('src/packages')/name
 spec=next(root.glob('*.nuspec'))
 m=E.parse(spec).find('{*}metadata')
 id,v=m.findtext('{*}id'),m.findtext('{*}version')
 url=f'https://api.nuget.org/v3-flatcontainer/{id.lower()}/{v}/{name}.nupkg'
 with urllib.request.urlopen(url,timeout=40) as req:
  z=zipfile.ZipFile(io.BytesIO(req.read()))
 for f in [spec.name,'LICENSE.txt','NOTICE.txt']:
  if (root/f).exists(): files.append((f,f))
 rows=[]
 for file,res in files:
  data=(root/file).read_bytes()
  if z.read(file)!=data:raise ValueError(file)
  rows.append(f'| {name} | {res} | {hashlib.sha256(data).hexdigest()} |')
 return rows
groups={}
for key,res in re.findall(r'"/res:\$(\w+),([^"]+)"',build):
 folder,file=paths[key].replace(chr(92),'/').split('/',1)
 groups.setdefault(folder,[]).append((file,res))
with ThreadPoolExecutor(4) as ex:
 rows=sum(ex.map(audit,groups.items()),[])
print(len(rows))
Path('docs/NUGET-HASHES.md').write_text('# NuGet SHA-256\n\nVerified against https://api.nuget.org/v3-flatcontainer/ · build.ps1\n\n| Package | Resource / file | SHA-256 |\n|---|---|---|\n'+'\n'.join(rows)+'\n',encoding='utf8')
