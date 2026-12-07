
import json, re, statistics

sup = json.load(open(r'C:\Users\LocalAcc\Documents\SUPTOSRT\tools\supdump\out\sup.json'))['events']
sup = [(e['start'], e['end']) for e in sup]

text = open(r'C:\Users\LocalAcc\Downloads\[zmk.pw]千惊万险Sorcerer.1977.4K.Remastered.Criterion.Collection.BluRay.1080p.DD5.1.x264.BMDru.srt','rb').read().decode('utf-8-sig').replace('\r\n','\n')
pat = re.compile(r'(\d+):(\d+):(\d+)[,.](\d+)\s*-->\s*(\d+):(\d+):(\d+)[,.](\d+)')
srt=[]
for b in re.split(r'\n\s*\n', text):
    lines=b.strip('\n').split('\n')
    for li,line in enumerate(lines):
        m=pat.search(line)
        if m:
            g=[int(x) for x in m.groups()]
            srt.append((g[0]*3600+g[1]*60+g[2]+g[3]/1000.0, g[4]*3600+g[5]*60+g[6]+g[7]/1000.0, '\n'.join(lines[li+1:])))
            break

# monotone greedy matching
TOL=1.5
pairs=[]; j=0
unmatched_srt=[]
for s,e,t in srt:
    best=None
    for k in range(j, min(j+4, len(sup))):
        d=abs(sup[k][0]-s)
        if d<=TOL and (best is None or d<best[0]): best=(d,k)
    if best is None:
        unmatched_srt.append((s,e,t[:40]))
    else:
        k=best[1]; pairs.append((s,e,sup[k][0],sup[k][1],s-sup[k][0],e-sup[k][1])); j=k+1

print('srt cues', len(srt), 'sup events', len(sup), 'paired', len(pairs), 'unmatched srt', len(unmatched_srt))
ds=[p[4] for p in pairs]; de=[p[5] for p in pairs]
for name,arr in (('dstart',ds),('dend',de)):
    a=sorted(arr)
    print('%s mean %+.3f median %+.3f p5 %+.3f p95 %+.3f min %+.3f max %+.3f' % (name, statistics.mean(arr), statistics.median(arr), a[int(.05*len(a))], a[int(.95*len(a))], a[0], a[-1]))
big=[(round(p[0],3),round(p[2],3),round(p[4],3),round(p[5],3)) for p in pairs if abs(p[4])>0.3 or abs(p[5])>0.3]
print('pairs with |d|>0.3s:', len(big))
for b in big[:30]: print('  srt %.3f  sup %.3f  ds=%+.3f de=%+.3f' % b)
print('unmatched srt first 25:')
for u in unmatched_srt[:25]: print('  %.3f-%.3f  %r' % (u[0],u[1],u[2]))
