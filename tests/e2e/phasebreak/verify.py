import os,sys,json,socket,struct,time,subprocess,threading,re,tempfile,signal,pathlib,contextlib
from pathlib import Path
if len(sys.argv) != 3: raise SystemExit("usage: python3 verify.py DISPOSABLE_UNITY_PROJECT NEW_OUTPUT_DIR")
repo=Path(__file__).resolve().parents[3]
ui=Path(sys.argv[1]).resolve();out=Path(sys.argv[2]).resolve();out.mkdir(exist_ok=False)
server_dir = next((p for p in (ui / 'Server', repo / 'Server', repo / 'PicoArena' / 'Server', repo / 'server') if (p / 'arena_server.py').is_file()), None)
if server_dir is None:
 raise SystemExit("cannot find PicoArena Server/arena_server.py")
sys.path.insert(0, str(server_dir)); import arena_server as game
game.discover_lan_interfaces = lambda: (["127.0.0.1"], ["127.0.0.1"])
def port(socktype):
 with socket.socket(socket.AF_INET,socktype) as s:s.bind(('127.0.0.1',0));return s.getsockname()[1]
h=port(socket.SOCK_STREAM);u=port(socket.SOCK_DGRAM);d=port(socket.SOCK_DGRAM)
player=ui/'Builds/Linux/PicoArena.x86_64'
srv=game.ArenaServer(host='127.0.0.1',http_port=h,udp_port=u,discovery_port=d,default_room='2486',quiet=True,allow_port_fallback=False,enable_mediamtx=False,build_hash_file=Path(str(player)+'.arena-build-hash.txt'))
srv.broadcast_addrs=['127.0.0.1']
red=socket.socket(socket.AF_INET,socket.SOCK_DGRAM);red.bind(('127.0.0.1',0));red.settimeout(.1);seen=set();redChannels=0;procs=[]
def redloop():
 global redChannels
 t=0;hdr=srv._lan_header
 while not stop.is_set():
  if time.monotonic()>=t:
   if not seen:
    red.sendto(hdr+bytes([game.MSG_JOIN_ROOM])+json.dumps(dict(id='redc0a01',name='EMBER',device='PC',code='2486',team=1,sessionKey='test-local-fixture',proto=4)).encode(),('127.0.0.1',u))
   red.sendto(hdr+struct.pack('<BII',5,123,1),('127.0.0.1',u));t=time.monotonic()+.35
  try:v,_=red.recvfrom(8192)
  except socket.timeout:continue
  typ=v[len(hdr):len(hdr)+1]
  if typ==bytes([game.MSG_CREW_CALL]):redChannels+=1
  elif typ==bytes([game.MSG_ROOM_STATE]):
   body=json.loads(v[len(hdr)+1:]);seen.add(body.get('state',''))
def waitfor(fn,n):
 t=time.monotonic()+n
 while time.monotonic()<t:
  if fn():return
  if any(p.poll() not in (None,0) for p in procs):raise RuntimeError('client ended early')
  time.sleep(.15)
 raise TimeoutError('expected transition not observed')
stop=threading.Event()
try:
 srv.start(); th=threading.Thread(target=redloop,daemon=True);th.start()
 for role,name in [('A','NOVA'),('B','FLINT'),('C','VEGA')]:
  home=out/('client-'+role);home.mkdir();environment={**os.environ,'HOME':str(home),'XDG_CONFIG_HOME':str(home/'prefs'),'LP_NUM_THREADS':'1','LIBGL_ALWAYS_SOFTWARE':'1'}
  args=[str(player),'-force-glcore','-screen-fullscreen','0','-screen-width','800','-screen-height','540','-job-worker-count','1','-arena-server','127.0.0.1','-server-port',str(u),'-http-port',str(h),'-room','2486','-team','1' if role=='C' else '0','-name',name,'-matchday-qa',str(out),role,'-logFile',str(out/(role+'.log'))]
  if role=='B':args+=['-batchmode','-nographics']
  procs.append(subprocess.Popen(args,env=environment,stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL))
 waitfor(lambda:all((out/(r+'-waiting')).exists() for r in 'ABC'),60)
 with srv.lock:
  room=srv.rooms['2486'];print('WAITING roles',[(p.name,p.team,p.slot) for p in room.players.values()],flush=True)
  assert len(room.players)==4 and len({p.addr for p in room.players.values()})==4
  room.start_match(countdown=1.6);packets=srv._collect_room_state_packets(room)
 srv._dispatch_udp(packets)
 waitfor(lambda:all((out/(r+'-ack')).exists() for r in 'AB') and (out/'A-02-队内接应.png').exists() and (out/'C-opposing-clear').exists(),35)
 with srv.lock:
  # Deterministic synthetic sports score, via unchanged server contact/score processing.
  # No manual change to winner, scores or player summary. All game users here are test fixtures.
  actor=next(p for p in room.players.values() if p.name=='NOVA')
  target=next(p for p in room.players.values() if p.name=='EMBER')
  assert room.apply_authoritative_hit(actor,target,room.rules.max_petals,time.monotonic(),target.head_pos)
  assert (room.blue_score,room.red_score)==(1,0)
  packets=srv._collect_room_state_packets(room)
 srv._dispatch_udp(packets)
 waitfor(lambda:all((out/(r+'-point')).exists() for r in 'ABC'),8)
 with srv.lock:
  room.finish_match();packets=srv._collect_room_state_packets(room);print('SUMMARY authoritative score',room.blue_score,room.red_score,'winner',room.winner,flush=True)
 srv._dispatch_udp(packets)
 waitfor(lambda:all((out/(r+'-summary')).exists() for r in 'ABC'),20)
 for p in procs:assert p.wait(timeout=8)==0
 assert redChannels==0 and {'WAITING','PLAYING','SUMMARY'}<=seen
 print('PASS 3 native Unity players, fourth UDP observer; same-side ask/ack, 0 team signals reached opposite observer and native opposing Unity player; server-processed controlled scoring fixture (1–0), referee-finished.',flush=True)
finally:
 stop.set()
 for p in procs:
  if p.poll() is None:p.terminate()
 for p in procs:
  try:p.wait(timeout=5)
  except subprocess.TimeoutExpired:p.kill();p.wait()
 srv.stop();red.close()
