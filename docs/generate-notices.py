from pathlib import Path
import urllib.request as u,xml.etree.ElementTree as E
def get(url):
 s=u.urlopen(url,timeout=20).read().decode('utf-8-sig')
 assert '<html' not in s.lower() and len(s)>500
 return s
a=['LapTool — Third-party notices']
for p in sorted(Path('src/packages').glob('*/*.nuspec')):
 m=E.parse(p).find('{*}metadata')
 key=m.findtext('{*}id')+' '+m.findtext('{*}version')
 repo=m.find('{*}repository')
 a.append('=== '+key+' ===')
 if repo is not None:
  url=repo.get('url').removesuffix('.git')
  a.append('Source code: '+url+'/tree/'+repo.get('commit'))
 if m.findtext('{*}license')=='MIT':
  a.append(get('https://raw.githubusercontent.com/dotnet/maintenance-packages/'+repo.get('commit')+'/LICENSE'))
 elif m.findtext('{*}license')=='MPL-2.0':
  a.append('Mozilla Public License 2.0 (see below)\n'+(m.findtext('{*}copyright') or m.findtext('{*}authors')))
 else:
  a.extend(x.read_text('utf-8-sig') for x in [p.parent/'LICENSE.txt',p.parent/'NOTICE.txt'] if x.exists())
a.append(get('https://raw.githubusercontent.com/spdx/license-list-data/v3.26.0/text/MPL-2.0.txt'))
a.append('PawnIO 2.2.0\nSource code: https://github.com/namazso/PawnIO/tree/2.2.0')
for f in ['README.md','COPYING']:
 a.append(get('https://raw.githubusercontent.com/namazso/PawnIO/2.2.0/'+f))
Path('src/ThirdPartyNotices.txt').write_bytes(('\n\n'.join(a)+'\n').replace('\r\n','\n').encode())
