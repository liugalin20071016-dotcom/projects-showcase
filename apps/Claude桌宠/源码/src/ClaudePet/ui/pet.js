// ClaudePet 渲染页。形象、动作数值全部来自 原型\v8-widget.html（定稿），这里只做三件事：
// 1. 去掉演示 UI；2. 输入改由宿主（C#）推送全局键鼠；3. 补上"等你批准""干完活了"两个状态。
// 注意：按键只在内存里用于动画，不写日志、不落盘。
(()=>{
const stage=document.getElementById('stage');
const host=window.chrome&&window.chrome.webview;
const send=o=>{if(host)host.postMessage(o)};
if(!window.THREE){send({t:'err',msg:'3D 库没加载出来'});return}
let R;
try{R=new THREE.WebGLRenderer({antialias:true,alpha:true})}catch(e){send({t:'err',msg:'这台电脑的 WebView2 不支持 WebGL'});return}
R.setPixelRatio(Math.min(2,window.devicePixelRatio||1));R.setClearColor(0x000000,0);R.outputEncoding=THREE.sRGBEncoding;
R.shadowMap.enabled=true;R.shadowMap.type=THREE.BasicShadowMap;
stage.appendChild(R.domElement);
const scene=new THREE.Scene();
const cam=new THREE.PerspectiveCamera(28,680/440,1,300);
let LITE=false,lastFrame=0,lastRaf=0,rafAvg=8,FPS=60,SHARP=true,MOTION='smooth';// 家用版 lite：最多 30 帧、像素密度最多 1.25（老电脑省电）。FPS = 自用版帧率上限（宿主设置，0 = 跟屏幕刷新率）
// SHARP（自用版，宿主设置，默认开）：画布按 2 倍设备像素画（4K 150% 时 3 倍 CSS 像素），合成时正好 2:1 缩小 = 2×2 超采样，边缘和键帽字更干净；家用版不开。
// MOTION：smooth（默认）= 动起来和醒着没动静都按上限画，睡着 30 帧；balanced = 以前的分档（醒着没动静 30 帧、睡着 20 帧、淡出时最多 30 帧）；saver = 最多 30 帧、睡着 20 帧
const fit=()=>{const w=window.innerWidth||680,h=window.innerHeight||440,d=window.devicePixelRatio||1;R.setPixelRatio(LITE?Math.min(1.25,d):Math.min(4,d*(SHARP?2:1)));R.setSize(w,h);cam.aspect=w/h;cam.updateProjectionMatrix();cam.updateMatrixWorld()};
fit();window.addEventListener('resize',()=>{fit();try{measure();quotaRelayout()}catch(e){}});
// 鼠标在哪只手：HS=+1 右手（默认），-1 左手。整个"用鼠标"相关的布置按 x 轴镜像。
// 键盘和鼠标都掉过头来朝着螃蟹（螃蟹面朝 +z、面朝用户），所以"螃蟹的右手边"在世界 -x（屏幕左侧）：MSX = 鼠标所在的世界 x 方向 = -HS。
let HS=1,MSX=-1;
function placeCam(){cam.position.set(3*MSX,27,51);cam.lookAt(3*MSX,4.8,-3);cam.updateMatrixWorld()}placeCam();
const C=h=>new THREE.Color(h).convertSRGBToLinear();
const clamp=(v,a,b)=>Math.max(a,Math.min(b,v)),ease=p=>p<.5?2*p*p:1-2*(1-p)*(1-p),eo=p=>1-(1-p)*(1-p);
scene.add(new THREE.AmbientLight(0xffffff,0.5));
const sun=new THREE.DirectionalLight(0xffffff,0.8);sun.position.set(-12,30,20);sun.castShadow=true;sun.shadow.mapSize.set(1024,1024);
Object.assign(sun.shadow.camera,{left:-30,right:30,top:26,bottom:-26,near:1,far:100});sun.shadow.camera.updateProjectionMatrix();sun.shadow.bias=-0.002;scene.add(sun);
const floor=new THREE.Mesh(new THREE.PlaneGeometry(160,110),new THREE.ShadowMaterial({opacity:0.2}));floor.rotation.x=-Math.PI/2;floor.receiveShadow=true;scene.add(floor);
const grad=new THREE.DataTexture(new Uint8Array([95,95,95,255,175,175,175,255,255,255,255,255]),3,1,THREE.RGBAFormat);grad.minFilter=grad.magFilter=THREE.NearestFilter;grad.generateMipmaps=false;grad.needsUpdate=true;
const toon=h=>new THREE.MeshToonMaterial({color:C(h),gradientMap:grad});
const VOX=new THREE.MeshToonMaterial({color:0xffffff,gradientMap:grad});
const BG={};const bx=(w,h,d)=>BG[w+','+h+','+d]||(BG[w+','+h+','+d]=new THREE.BoxGeometry(w,h,d));
function mk(geo,mat,x,y,z,parent,cast=true){const m=new THREE.Mesh(geo,mat);m.position.set(x,y,z);m.castShadow=cast;m.receiveShadow=true;(parent||scene).add(m);return m}
function voxels(list,parent,geo){const im=new THREE.InstancedMesh(geo,VOX,list.length),m=new THREE.Matrix4();
list.forEach((v,i)=>{m.makeTranslation(v[0],v[1],v[2]);im.setMatrixAt(i,m);im.setColorAt(i,C(v[3]))});im.instanceMatrix.needsUpdate=true;im.instanceColor.needsUpdate=true;im.castShadow=true;parent.add(im);return im}
const jit=()=>0.985+Math.random()*0.03;
const VTX=new THREE.MeshToonMaterial({color:0xffffff,gradientMap:grad,vertexColors:true}),DIRS=[[1,0,0],[-1,0,0],[0,1,0],[0,-1,0],[0,0,1],[0,0,-1]];
function voxMesh(list,parent){const key=(x,y,z)=>Math.round(x*2)+','+Math.round(y*2)+','+Math.round(z*2),set=new Set(list.map(v=>key(v[0],v[1],v[2])));
const pos=[],nor=[],col=[],c=new THREE.Color(),n=new THREE.Vector3(),u=new THREE.Vector3(),w=new THREE.Vector3();
for(const v of list){c.copy(C(v[3])).multiplyScalar(v[4]||1);
for(const d of DIRS){if(set.has(key(v[0]+d[0],v[1]+d[1],v[2]+d[2])))continue;n.set(d[0],d[1],d[2]);u.set(d[0]?0:1,d[0]?1:0,0);w.crossVectors(n,u);
const P=[[-1,-1],[1,-1],[1,1],[-1,1]].map(([a,b])=>[v[0]+(n.x+a*u.x+b*w.x)/2,v[1]+(n.y+a*u.y+b*w.y)/2,v[2]+(n.z+a*u.z+b*w.z)/2]);
[0,1,2,0,2,3].forEach(i=>{pos.push(...P[i]);nor.push(n.x,n.y,n.z);col.push(c.r,c.g,c.b)})}}
const g=new THREE.BufferGeometry();g.setAttribute('position',new THREE.Float32BufferAttribute(pos,3));g.setAttribute('normal',new THREE.Float32BufferAttribute(nor,3));g.setAttribute('color',new THREE.Float32BufferAttribute(col,3));
const m=new THREE.Mesh(g,VTX);m.castShadow=true;m.receiveShadow=false;parent.add(m);return m}
function pixCanvas(w,h,draw){const cv=document.createElement('canvas');cv.width=w;cv.height=h;draw(cv.getContext('2d'));const t=new THREE.CanvasTexture(cv);t.encoding=THREE.sRGBEncoding;t.magFilter=t.minFilter=THREE.NearestFilter;t.generateMipmaps=false;return t}
function pixText(x,ch,cx,cy,size,col){const t=document.createElement('canvas');t.width=t.height=20;const c=t.getContext('2d');c.font='bold '+size+'px monospace';c.textAlign='center';c.textBaseline='middle';c.fillStyle='#000';c.fillText(ch,10,10.5);
const d=c.getImageData(0,0,20,20).data;x.fillStyle=col;for(let j=0;j<20;j++)for(let i=0;i<20;i++)if(d[(j*20+i)*4+3]>110)x.fillRect(cx-10+i,cy-10+j,1,1)}
function pattern(rows,map){return pixCanvas(rows[0].length,rows.length,x=>rows.forEach((r,j)=>[...r].forEach((c,i)=>{if(map[c]){x.fillStyle=map[c];x.fillRect(i,j,1,1)}})))}
function pixStr(x,s,W,H,size,col){const t=document.createElement('canvas');t.width=W;t.height=H;const c=t.getContext('2d');c.font='bold '+size+'px monospace';c.textAlign='center';c.textBaseline='middle';c.fillStyle='#000';c.fillText(s,W/2,H/2+0.5);
const d=c.getImageData(0,0,W,H).data;x.fillStyle=col;for(let j=0;j<H;j++)for(let i=0;i<W;i++)if(d[(j*W+i)*4+3]>110)x.fillRect(i,j,1,1)}
// 键帽上的字和飞键帽上的字都用手画的像素字模（系统字体在这么小的尺寸下会糊，符号会被切掉，箭头可能显示不出来）。
// FONT3：3×5（M、N、W 和左右箭头稍宽），用在键盘上的键帽和长键名；FONT5：5×7，用在飞键帽上的单个字符，包括按住 Shift 打出的符号。
const FONT3={"A":".#.|#.#|###|#.#|#.#","B":"##.|#.#|##.|#.#|##.","C":".##|#..|#..|#..|.##","D":"##.|#.#|#.#|#.#|##.","E":"###|#..|##.|#..|###","F":"###|#..|##.|#..|#..","G":".##|#..|#.#|#.#|.##","H":"#.#|#.#|###|#.#|#.#","I":"###|.#.|.#.|.#.|###","J":"..#|..#|..#|#.#|.#.","K":"#.#|#.#|##.|#.#|#.#","L":"#..|#..|#..|#..|###","M":"#...#|##.##|#.#.#|#...#|#...#","N":"#..#|##.#|#.##|#..#|#..#","O":".#.|#.#|#.#|#.#|.#.","P":"##.|#.#|##.|#..|#..","Q":".#.|#.#|#.#|##.|.##","R":"##.|#.#|##.|#.#|#.#","S":".##|#..|.#.|..#|##.","T":"###|.#.|.#.|.#.|.#.","U":"#.#|#.#|#.#|#.#|###","V":"#.#|#.#|#.#|#.#|.#.","W":"#...#|#...#|#.#.#|##.##|#...#","X":"#.#|#.#|.#.|#.#|#.#","Y":"#.#|#.#|.#.|.#.|.#.","Z":"###|..#|.#.|#..|###","0":"###|#.#|#.#|#.#|###","1":".#.|##.|.#.|.#.|###","2":"##.|..#|.#.|#..|###","3":"##.|..#|.#.|..#|##.","4":"#.#|#.#|###|..#|..#","5":"###|#..|##.|..#|##.","6":".##|#..|###|#.#|###","7":"###|..#|.#.|.#.|.#.","8":"###|#.#|###|#.#|###","9":"###|#.#|###|..#|##.","`":"#.|.#|..|..|..","-":"...|...|###|...|...","=":"...|###|...|###|...","[":"##|#.|#.|#.|##","]":"##|.#|.#|.#|##","\\":"#..|#..|.#.|..#|..#",";":".|#|.|#|#","'":"#|#|.|.|.",",":".|.|.|#|#",".":".|.|.|.|#","/":"..#|..#|.#.|#..|#..","↑":".#.|###|.#.|.#.|.#.","↓":".#.|.#.|.#.|###|.#.","←":"..#..|.#...|#####|.#...|..#..","→":"..#..|...#.|#####|...#.|..#.."};
const FONT5={"A":".###.|#...#|#...#|#####|#...#|#...#|#...#","B":"####.|#...#|#...#|####.|#...#|#...#|####.","C":".###.|#...#|#....|#....|#....|#...#|.###.","D":"####.|#...#|#...#|#...#|#...#|#...#|####.","E":"#####|#....|#....|####.|#....|#....|#####","F":"#####|#....|#....|####.|#....|#....|#....","G":".###.|#...#|#....|#.###|#...#|#...#|.####","H":"#...#|#...#|#...#|#####|#...#|#...#|#...#","I":".###.|..#..|..#..|..#..|..#..|..#..|.###.","J":"..###|...#.|...#.|...#.|...#.|#..#.|.##..","K":"#...#|#..#.|#.#..|##...|#.#..|#..#.|#...#","L":"#....|#....|#....|#....|#....|#....|#####","M":"#...#|##.##|#.#.#|#.#.#|#...#|#...#|#...#","N":"#...#|#...#|##..#|#.#.#|#..##|#...#|#...#","O":".###.|#...#|#...#|#...#|#...#|#...#|.###.","P":"####.|#...#|#...#|####.|#....|#....|#....","Q":".###.|#...#|#...#|#...#|#.#.#|#..#.|.##.#","R":"####.|#...#|#...#|####.|#.#..|#..#.|#...#","S":".####|#....|#....|.###.|....#|....#|####.","T":"#####|..#..|..#..|..#..|..#..|..#..|..#..","U":"#...#|#...#|#...#|#...#|#...#|#...#|.###.","V":"#...#|#...#|#...#|#...#|#...#|.#.#.|..#..","W":"#...#|#...#|#...#|#.#.#|#.#.#|#.#.#|.#.#.","X":"#...#|#...#|.#.#.|..#..|.#.#.|#...#|#...#","Y":"#...#|#...#|.#.#.|..#..|..#..|..#..|..#..","Z":"#####|....#|...#.|..#..|.#...|#....|#####","0":".###.|#...#|#..##|#.#.#|##..#|#...#|.###.","1":"..#..|.##..|..#..|..#..|..#..|..#..|.###.","2":".###.|#...#|....#|...#.|..#..|.#...|#####","3":"#####|...#.|..#..|...#.|....#|#...#|.###.","4":"...#.|..##.|.#.#.|#..#.|#####|...#.|...#.","5":"#####|#....|####.|....#|....#|#...#|.###.","6":"..##.|.#...|#....|####.|#...#|#...#|.###.","7":"#####|....#|...#.|..#..|.#...|.#...|.#...","8":".###.|#...#|#...#|.###.|#...#|#...#|.###.","9":".###.|#...#|#...#|.####|....#|...#.|.##..","`":".#...|..#..|...#.|.....|.....|.....|.....","-":".....|.....|.....|#####|.....|.....|.....","=":".....|.....|#####|.....|#####|.....|.....","[":".###.|.#...|.#...|.#...|.#...|.#...|.###.","]":".###.|...#.|...#.|...#.|...#.|...#.|.###.","\\":"#....|#....|.#...|..#..|...#.|....#|....#",";":".....|..#..|..#..|.....|..#..|..#..|.#...","'":"..#..|..#..|.#...|.....|.....|.....|.....",",":".....|.....|.....|.....|..#..|..#..|.#...",".":".....|.....|.....|.....|.....|.##..|.##..","/":"....#|....#|...#.|..#..|.#...|#....|#....","!":"..#..|..#..|..#..|..#..|..#..|.....|..#..","@":".###.|#...#|#.###|#.#.#|#.###|#....|.###.","#":".#.#.|.#.#.|#####|.#.#.|#####|.#.#.|.#.#.","$":"..#..|.####|#.#..|.###.|..#.#|####.|..#..","%":"##..#|##..#|...#.|..#..|.#...|#..##|#..##","^":"..#..|.#.#.|#...#|.....|.....|.....|.....","&":".##..|#..#.|#.#..|.#...|#.#.#|#..#.|.##.#","*":".....|..#..|#.#.#|.###.|#.#.#|..#..|.....","(":"...#.|..#..|.#...|.#...|.#...|..#..|...#.",")":".#...|..#..|...#.|...#.|...#.|..#..|.#...","_":".....|.....|.....|.....|.....|.....|#####","+":".....|..#..|..#..|#####|..#..|..#..|.....","{":"...##|..#..|..#..|.#...|..#..|..#..|...##","}":"##...|..#..|..#..|...#.|..#..|..#..|##...","|":"..#..|..#..|..#..|..#..|..#..|..#..|..#..",":":".....|.##..|.##..|.....|.##..|.##..|.....","\"":".#.#.|.#.#.|.#.#.|.....|.....|.....|.....","<":"...#.|..#..|.#...|#....|.#...|..#..|...#.",">":".#...|..#..|...#.|....#|...#.|..#..|.#...","?":".###.|#...#|....#|...#.|..#..|.....|..#..","~":".....|.....|.#...|#.#.#|...#.|.....|.....","↑":"..#..|.###.|#.#.#|..#..|..#..|..#..|..#..","↓":"..#..|..#..|..#..|..#..|#.#.#|.###.|..#..","←":".....|..#..|.#...|#####|.#...|..#..|.....","→":".....|..#..|...#.|#####|...#.|..#..|....."};
const LEGEND={Home:'HM',PageUp:'PU',PageDown:'PD',ContextMenu:'MNU'};
function glyphW(font,s){let w=0;[...s].forEach((ch,n)=>{const g=font[ch];w+=(g?g.split('|')[0].length:3)+(n?1:0)});return w}
// 用像素字模画一串字：每个字模像素画成 sx×sy
function drawPix(x,font,s,x0,y0,sx,sy){let cx=x0;[...s].forEach(ch=>{const g=font[ch];if(!g){cx+=4*sx;return}const rows=g.split('|');
rows.forEach((r,j)=>{for(let i=0;i<r.length;i++)if(r[i]==='#')x.fillRect(cx+i*sx,y0+j*sy,sx,sy)});cx+=(rows[0].length+1)*sx})}
// 键盘上的键帽字：每 1U 宽 12 个纹理像素（屏幕上约 2 像素一格，笔画粗细一致、字不会太大）；字模竖向画 2 倍，抵消镜头斜视的压扁
function keyLegend(label,w,col){const s=label.toUpperCase(),W=Math.round(w*12),H=12,gw=glyphW(FONT3,s),sy=2;
const x0=Math.max(0,Math.floor((W-gw)/2)),y0=Math.floor((H-5*sy)/2);return pixCanvas(W,H,x=>{x.fillStyle=col;drawPix(x,FONT3,s,x0,y0,1,sy)})}

const KBY=1.85,PAL=[0xff5e5b,0xffc93c,0x3ddc97,0x4cc9f0,0xb388ff],U=1.55,MG=0.7,KW=18.25*U+2*MG,KD=6.25*U+2*MG;
// 键盘掉头 180°：F 键那排在 +z（靠近用户），空格在 -z，键帽字的上方朝 +z——螃蟹面朝 +z 站在上面，字是正着给它看的（用户看是倒的）。
// 键位坐标全部按世界坐标算好（x、z 都取反），踩键、亮灯、光圈、灯带闪光都直接用这些坐标，自然跟着对上。
const KB=new THREE.Group();scene.add(KB);
mk(bx(KW,1.1,KD),toon(0x37302e),0,0.55,0,KB);mk(bx(KW-0.8,0.12,KD-0.8),toon(0x4a423f),0,1.12,0,KB);
const screws=[];[[-1,-1],[1,-1],[-1,1],[1,1]].forEach(([a,b])=>{const x=a*(KW/2-0.35),z=b*(KD/2-0.35);screws.push({b,m:[mk(bx(0.4,0.1,0.4),toon(0x8c8380),x,1.16,z,KB,false),mk(bx(0.4,0.12,0.1),toon(0x2a2422),x,1.2,z,KB,false)]})});
// 灯带在朝用户的那一面（+z 前沿），跟着打字闪。自用版搭额度显示块时整条拆掉（led 置空），家用版没有额度圆环，灯带照旧
const LEDN=28;let led=new THREE.InstancedMesh(bx(0.66,0.34,0.16),new THREE.MeshBasicMaterial({color:0xffffff}),LEDN),lm=new THREE.Matrix4();
for(let i=0;i<LEDN;i++){lm.makeTranslation(-13.5+i,0.55,KD/2+0.03);led.setMatrixAt(i,lm)}led.instanceMatrix.needsUpdate=true;for(let i=0;i<LEDN;i++)led.setColorAt(i,C(0x333333));KB.add(led);
// 键盘线：掉头后键盘的"上沿"朝着用户，线改从侧面（远离鼠标的那一端、靠上沿的位置）出来，顺着侧边往后拖，不朝用户伸
const kbCable=new THREE.Group();KB.add(kbCable);
voxels(Array.from({length:22},(_,i)=>[KW/2+0.35+Math.min(i,3)*0.18+(i>3?Math.sin((i-3)*0.7)*0.3:0),0.3+(i%3===0?0.1:0),KD/2-1.4-i*0.62,0x2b2626]),kbCable,bx(0.6,0.6,0.6));
kbCable.scale.x=-MSX;
const keys={},keyMeshes=[];
// 大写锁定：读系统真实状态（宿主 GetKeyState 推送）。打开时 Caps 键常亮并微微按下，键盘右上角指示灯亮，灯带底色染绿；切换那一下有动画
// 指示灯在"螃蟹看过去的右上角"：上沿（+z）、螃蟹右手那端（-x）。搭了额度显示块以后会被它挡住，就挪到显示块上沿的平台上（同一端）
const CAPSC=C(0x9dff5c),CAPSOFF=C(0x2f3a2c);let capsOn=false,capsT0=-1e9;
const capsLed=mk(bx(0.6,0.14,0.32),new THREE.MeshBasicMaterial({color:CAPSOFF}),-(KW/2-1.3),1.16,KD/2-0.36,KB,false);
const Lr=s=>[...s].map(c=>['Key'+c,c,1]),Dg=s=>[...s].map(c=>['Digit'+c,c,1]),G=w=>[null,null,w];
const LAYOUT=[
[['Escape','Esc',1],G(1),['F1','F1',1],['F2','F2',1],['F3','F3',1],['F4','F4',1],G(.5),['F5','F5',1],['F6','F6',1],['F7','F7',1],['F8','F8',1],G(.5),['F9','F9',1],['F10','F10',1],['F11','F11',1],['F12','F12',1],G(.25),['PrintScreen','Prt',1],['ScrollLock','Scr',1],['Pause','Pse',1]],
[['Backquote','`',1],...Dg('1234567890'),['Minus','-',1],['Equal','=',1],['Backspace','Back',2],G(.25),['Insert','Ins',1],['Home','Home',1],['PageUp','PgUp',1]],
[['Tab','Tab',1.5],...Lr('QWERTYUIOP'),['BracketLeft','[',1],['BracketRight',']',1],['Backslash','\\',1.5],G(.25),['Delete','Del',1],['End','End',1],['PageDown','PgDn',1]],
[['CapsLock','Caps',1.75],...Lr('ASDFGHJKL'),['Semicolon',';',1],['Quote',"'",1],['Enter','Enter',2.25]],
[['ShiftLeft','Shift',2.25],...Lr('ZXCVBNM'),['Comma',',',1],['Period','.',1],['Slash','/',1],['ShiftRight','Shift',2.75],G(1.25),['ArrowUp','↑',1]],
[['ControlLeft','Ctrl',1.25],['MetaLeft','Win',1.25],['AltLeft','Alt',1.25],['Space','',6.25],['AltRight','Alt',1.25],['FnKey','Fn',1.25],['ContextMenu','Menu',1.25],['ControlRight','Ctrl',1.25],G(.25),['ArrowLeft','←',1],['ArrowDown','↓',1],['ArrowRight','→',1]]];
const ROWY=[0,1.25,2.25,3.25,4.25,5.25];
function keyColor(id,label,w){if(id==='Escape')return 0xff7a52;if(id==='Enter')return 0xffc93c;if(id.startsWith('Arrow'))return 0x8fd8f8;if(w!==1||label.length>1&&!/^F\d/.test(label)||['PrintScreen','ScrollLock','Pause'].includes(id))return 0xe6d8bf;if(/^F[5-8]$/.test(id))return 0xeee2cb;return 0xfff3dc}
LAYOUT.forEach((row,r)=>{let xu=0;row.forEach(([id,label,w])=>{if(!id){xu+=w;return}
const cw=w*U-0.17,cd=U-0.17,x=KW/2-MG-(xu+w/2)*U,z=KD/2-MG-(ROWY[r]+0.5)*U;xu+=w;// 掉头：原来的 (x,z) 取反
const base=keyColor(id,label,w),mat=toon(base);mat.emissive=new THREE.Color(0);const g=new THREE.Group();g.position.set(x,1.1,z);KB.add(g);
const m=mk(bx(cw,0.75,cd),mat,0,0.375,0,g);m.userData.ch=id;keyMeshes.push(m);
if(label){const lg=new THREE.Mesh(new THREE.PlaneGeometry(cw*0.94,cd*0.94),new THREE.MeshBasicMaterial({map:keyLegend(LEGEND[id]||label,w,base===0xfff3dc||base===0xeee2cb?'#4a3f37':'#3b322c'),transparent:true,depthWrite:false}));
lg.rotation.set(-Math.PI/2,0,Math.PI);lg.position.y=0.77;g.add(lg)}// 字的上方朝 +z（给面朝 +z 的螃蟹看）
keys[id]={g,mat,x,z,w,label,base:C(base),gc:C(PAL[r%5]),glow:0}})});

// 鼠标也掉头：按键一头朝 +z（螃蟹面朝的方向），手掌那头（小灯）朝 -z。左键在螃蟹的左手边（+x），右键在 -x。
// 放在螃蟹自己的右手边（世界 -x，屏幕左侧），"左右手"设置换边时整体镜像到 +x。
const MH={x:18.8,z:1.6},MS=new THREE.Group();MS.position.set(MH.x*MSX,0,MH.z);scene.add(MS);
mk(bx(2.8,0.7,3.8),toon(0xfff3dc),0,0.35,0,MS);mk(bx(2.3,0.5,3.0),toon(0xfff3dc),0,0.95,-0.3,MS);
const mBtn=[1,-1].map((s,i)=>{const mat=toon(0xf1e4cc);mat.emissive=new THREE.Color(0);mk(bx(1.05,0.25,1.3),mat,s*0.6,1.12,1.15,MS);return{mat,glow:0,base:C(0xf1e4cc),gc:C(i?0x4cc9f0:0x3ddc97)}});
const mWheel=mk(bx(0.35,0.42,0.6),toon(0x37302e),0,1.28,1.15,MS);
const mLed=mk(bx(0.3,0.12,0.3),new THREE.MeshBasicMaterial({color:C(0xff5e5b)}),0,1.24,-1.4,MS,false);
// 鼠标线（软线）：一头接鼠标按键那头的护套，一头插在键盘侧面、靠顶边（掉头后朝用户、额度圆环那条边）那一角的接口上。
// 中间是一串 verlet 质点：有重力（从接口垂到桌面）、桌面摩擦（拖得动、停得住）、相邻质点定长（拉不长）、隔一个质点不许折太狠（不打死结），
// 再加一股很弱的力把线慢慢拉回一道好看的弧（鼠标停下后线自己慢慢理顺），所以鼠标一动线会被拖着走、慢半拍、松了就堆在桌上。
// 线不进键盘和鼠标的盒子（留 0.3 格边，吸附后的体素也碰不到模型）。
// 画的时候按 0.3 格的世界网格吸附成一格接一格的体素（相邻两格只差一个方向，没有缝），保住像素风。
// 线静止（两头不动、质点都停了）时整段跳过，不额外耗电；格子没变也不重传实例矩阵。
mk(bx(0.5,0.34,0.36),toon(0x4a423f),0,0.21,1.98,MS,false);// 鼠标那头的护套
const kbPort=new THREE.Group();KB.add(kbPort);// 键盘接口：子组 +x = 朝鼠标那侧往外，换手时按 x 镜像
mk(bx(0.08,0.62,0.86),toon(0x1e1a19),0.04,0,0,kbPort,false);mk(bx(0.44,0.4,0.52),toon(0x4a423f),0.26,0,0,kbPort,false);
const CG=0.3,CN=22,CFREE0=2,CFREE1=CN-3,cab={p:[],q:[],t:[],seg:0.5,len:10,sleep:0,key:'',ax:NaN,az:NaN,px:NaN,pz:NaN};
for(let i=0;i<CN;i++){cab.p.push(new THREE.Vector3());cab.q.push(new THREE.Vector3());cab.t.push(new THREE.Vector3())}
const cabIM=new THREE.InstancedMesh(bx(CG,CG,CG),toon(0x2b2626),480);cabIM.count=0;cabIM.castShadow=true;cabIM.receiveShadow=true;cabIM.frustumCulled=false;scene.add(cabIM);
const cA=new THREE.Vector3(),cP=new THREE.Vector3(),cM=new THREE.Matrix4();
// 两头（x、z 是世界坐标）：鼠标护套口、键盘接口口。mx/mz = 鼠标中心
function cabEnds(mx,mz){cA.set(mx,0.2,mz+2.25);cP.set(MSX*(KW/2+0.5),0.45,kbPort.position.z)}
// 好看的弧：三次贝塞尔，从鼠标头朝前（+z）出来，绕回来平着插进接口。只管 x、z。
// 以前按贝塞尔参数 t 均分取目标点，弧长又比线短 12%：目标点之间的间距比线段短，弱拉力和定长约束互相顶，线就被挤成 Z 字 / 打结。
// 现在先把弧的鼓度 k 调到弧长正好等于线长（鼠标靠近时弧鼓出去，远了就绷直），再按弧长等距取目标点，拉力和定长不再打架。
// 折线：0 = 鼠标护套口，1..CS+1 = 贝塞尔采样，CS+2 = 键盘接口口；cBl = 累计长度（只算 x、z）
const CS=40,CW=CS+3,cBx=new Float64Array(CW),cBz=new Float64Array(CW),cBl=new Float64Array(CW);
function cabCurve(k){const ax=cA.x,az=cA.z+0.3,bx_=cP.x+MSX*0.3,bz=cP.z,c1x=ax+MSX*0.8*k,c1z=az+3.2*k,c2x=bx_+MSX*2.6*k,c2z=bz+1.1*k;
cBx[0]=cA.x;cBz[0]=cA.z;cBx[CW-1]=cP.x;cBz[CW-1]=cP.z;
for(let i=0;i<=CS;i++){const t=i/CS,u=1-t,a=u*u*u,b=3*u*u*t,c=3*u*t*t,d=t*t*t;cBx[i+1]=a*ax+b*c1x+c*c2x+d*bx_;cBz[i+1]=a*az+b*c1z+c*c2z+d*bz}
let L=0;cBl[0]=0;for(let i=1;i<CW;i++){L+=Math.hypot(cBx[i]-cBx[i-1],cBz[i]-cBz[i-1]);cBl[i]=L}return L}
// len > 0：把鼓度调到弧长 ≈ len（二分）；len = 0：用原始鼓度（量线长用）
function cabRest(out,len){let k=1;if(len>0){let lo=0.2,hi=4;if(cabCurve(lo)>=len)k=lo;else if(cabCurve(hi)<=len)k=hi;else for(let n=0;n<14;n++){k=(lo+hi)/2;if(cabCurve(k)<len)lo=k;else hi=k}}
const L=cabCurve(k);let j=1;
for(let i=1;i<CN-1;i++){const s=L*i/(CN-1);while(j<CW-1&&cBl[j]<s)j++;const f=(s-cBl[j-1])/Math.max(1e-6,cBl[j]-cBl[j-1]);out[i].set(cBx[j-1]+(cBx[j]-cBx[j-1])*f,0.15,cBz[j-1]+(cBz[j]-cBz[j-1])*f)}
out[0].copy(cA);out[CN-1].copy(cP);return L}
function cabPin(){const P=cab.p,s=cab.seg;P[0].copy(cA);P[1].set(cA.x,0.16,cA.z+s);P[CN-1].copy(cP);P[CN-2].set(cP.x+MSX*s,0.3,cP.z);
for(const i of [0,1,CN-2,CN-1])cab.q[i].copy(P[i])}
function cabReset(){kbPort.position.x=MSX*KW/2;kbPort.scale.x=MSX;
cabEnds(MH.x*MSX,MH.z);cab.len=cabRest(cab.t,0)*1.12;cab.seg=cab.len/(CN-1);// 比好看的弧长一点，留点松弛（多出来的长度让弧鼓出去一点）
cabEnds(MS.position.x,MS.position.z);cabRest(cab.t,cab.len);for(let i=0;i<CN;i++){cab.p[i].copy(cab.t[i]);cab.q[i].copy(cab.t[i])}cabPin();cab.sleep=0;cab.key='';cab.ax=cab.px=cab.pz=NaN;cabDraw()}
// 把点推出一个 xz 盒子（只在盒子高度以下才算）。上一刻在盒子外：从它进来的那一面推回去（以前一律推向最浅的一面，
// 鼠标快速扫过线时，会把一个点推到鼠标另一侧、相邻的点留在这一侧，线就绕着鼠标打结）；上一刻也在里面才推向最浅的一面
function cabOut(p,q,x0,x1,z0,z1,top,sx=0,sz=0){if(p.y>top||p.x<=x0||p.x>=x1||p.z<=z0||p.z>=z1)return;
const oa=x0-sx-q.x,ob=q.x-(x1-sx),oc=z0-sz-q.z,od=q.z-(z1-sz),om=Math.max(oa,ob,oc,od);// sx,sz = 盒子这一步挪了多少（和上一刻的盒子比）
if(om>0){if(om===oa)p.x=x0;else if(om===ob)p.x=x1;else if(om===oc)p.z=z0;else p.z=z1;return}
const a=p.x-x0,b=x1-p.x,c=p.z-z0,d=z1-p.z,m=Math.min(a,b,c,d);if(m===a)p.x=x0;else if(m===b)p.x=x1;else if(m===c)p.z=z0;else p.z=z1}
function cabStep(h,sx=0,sz=0){const P=cab.p,Q=cab.q,T=cab.t,s=cab.seg,M=0.32,kzF=kbFront,pull=1-Math.exp(-h*2.4);let mv=0;
for(let i=CFREE0;i<=CFREE1;i++){const p=P[i],q=Q[i],vx=(p.x-q.x)*0.96,vy=(p.y-q.y)*0.96,vz=(p.z-q.z)*0.96;q.copy(p);
p.x+=vx+(T[i].x-p.x)*pull;p.y+=vy-38*h*h;p.z+=vz+(T[i].z-p.z)*pull;
if(p.y<=0.15){p.y=0.15;p.x=q.x+(p.x-q.x)*0.7;p.z=q.z+(p.z-q.z)*0.7}}// 贴着桌面：摩擦
const mx=MS.position.x,mz=MS.position.z;
for(let it=0;it<10;it++){
for(let i=0;i<CN-1;i++){const a=P[i],b=P[i+1],wa=i>=CFREE0&&i<=CFREE1?1:0,wb=i+1>=CFREE0&&i+1<=CFREE1?1:0;if(!wa&&!wb)continue;
const dx=b.x-a.x,dy=b.y-a.y,dz=b.z-a.z,d=Math.hypot(dx,dy,dz)||1e-6,k=(d-s)/d/(wa+wb);
a.x+=dx*k*wa;a.y+=dy*k*wa;a.z+=dz*k*wa;b.x-=dx*k*wb;b.y-=dy*k*wb;b.z-=dz*k*wb}
for(let i=0;i<CN-2;i++){const a=P[i],b=P[i+2],dx=b.x-a.x,dz=b.z-a.z,d=Math.hypot(dx,dz)||1e-6,mn=1.75*s;if(d>=mn)continue;// 弯得太狠就撑开：隔一点至少 1.75 段（每处拐角不小于约 120°，不会折成死弯）
const wa=i>=CFREE0?1:0,wb=i+2<=CFREE1?1:0;if(!wa&&!wb)continue;const k=(d-mn)/d/(wa+wb);a.x+=dx*k*wa;a.z+=dz*k*wa;b.x-=dx*k*wb;b.z-=dz*k*wb}
for(let i=CFREE0;i<=CFREE1;i++){const p=P[i],q=Q[i];cabOut(p,q,-KW/2-M,KW/2+M,-KD/2-M,kzF+M,1.1+M);cabOut(p,q,mx-1.4-M,mx+1.4+M,mz-1.9-M,mz+2.16,1.3,sx,sz);if(p.y<0.15)p.y=0.15}}
for(let i=CFREE0;i<=CFREE1;i++)mv=Math.max(mv,Math.abs(P[i].x-Q[i].x)+Math.abs(P[i].y-Q[i].y)+Math.abs(P[i].z-Q[i].z));return mv}
function cabTick(dt){const mx=MS.position.x,mz=MS.position.z,moved=Math.abs(mx-cab.ax)+Math.abs(mz-cab.az)>1e-4;
if(!moved&&cab.sleep>20)return;// 线静止：什么都不算
cab.ax=mx;cab.az=mz;cabEnds(mx,mz);cabRest(cab.t,cab.len);
const n=Math.min(6,Math.max(1,Math.ceil(dt/0.0085))),h=dt/n;let mv=0;
const sx=isNaN(cab.px)?0:mx-cab.px,sz=isNaN(cab.pz)?0:mz-cab.pz;cab.px=mx;cab.pz=mz;
for(let i=0;i<n;i++){cabPin();mv=Math.max(mv,cabStep(h,i?0:sx,i?0:sz))}
cab.sleep=moved||mv>0.0006?0:cab.sleep+1;cabDraw()}
// 按世界网格吸附成体素；两格之间一个方向一个方向地补格子，保证面挨着面
function cabDraw(){const P=cab.p,f=v=>Math.floor(v/CG),cells=[],seen=new Set();let li=0,lj=0,lk=0,has=false;
const add=(i,j,k)=>{const key=i+','+j+','+k;if(!seen.has(key)){seen.add(key);cells.push(i,j,k)}};
for(let s=0;s<CN-1;s++){const a=P[s],b=P[s+1],m=Math.max(1,Math.ceil(a.distanceTo(b)/(CG*0.5)));
for(let u=s?1:0;u<=m;u++){const t=u/m,i=f(a.x+(b.x-a.x)*t),j=f(a.y+(b.y-a.y)*t),k=f(a.z+(b.z-a.z)*t);
if(has)while(li!==i||lj!==j||lk!==k){if(li!==i)li+=Math.sign(i-li);else if(lk!==k)lk+=Math.sign(k-lk);else lj+=Math.sign(j-lj);add(li,lj,lk)}
else{add(i,j,k);li=i;lj=j;lk=k;has=true}}}
const key=cells.join(',');if(key===cab.key)return;cab.key=key;const n=Math.min(cabIM.instanceMatrix.count,cells.length/3);
for(let c=0;c<n;c++){cM.makeTranslation((cells[c*3]+0.5)*CG,(cells[c*3+1]+0.5)*CG,(cells[c*3+2]+0.5)*CG);cabIM.setMatrixAt(c,cM)}
cabIM.count=n;cabIM.instanceMatrix.needsUpdate=true}
const mo={x:0,z:0,press:0};
kbPort.position.set(MSX*KW/2,0.45,KD/2-0.9);cabReset();// 接口离顶边那一角 0.9 格（加了额度圆环的宽边框后跟着挪到新的顶边）

const BC=0xe8673c,LC=0xf3824f,TC=0xffa06c,SC=0xbd4a26,DK=0x2a1611,HL=0xffc79c;
const crab=new THREE.Group();scene.add(crab);const yawG=new THREE.Group();crab.add(yawG);const tilt=new THREE.Group();yawG.add(tilt);const body=new THREE.Group();tilt.add(body);
const cells=[];for(let x=0;x<12;x++)for(let y=0;y<8;y++)for(let z=0;z<4;z++){let c=BC;if(y===7)c=LC;if(y===7&&z===3)c=TC;if(y===0||z===0)c=SC;if(x===11&&y<7&&z>0&&y>0)c=0xdf6e45;if(x===0&&z===3&&y>=3&&y<7)c=LC;
if((x===1&&y===6&&z===3)||(x===2&&y===7&&z===3)||(x===1&&y===7&&z===2))c=HL;cells.push([x-5.5,y+2.5,z-1.5,c,jit()])}
voxMesh(cells,body);
const FZ=2.0;
const EYEM=new THREE.MeshBasicMaterial({color:C(DK)});
// 眼睛高光：一颗白色小方块，在眼珠里朝光标的方向一格一格挪（没有光标时停在左上角，和身体高光同一个光源方向），眯眼、闭眼时收起
const EYEHL=new THREE.MeshBasicMaterial({color:0xffffff});
const eyes=[-3.5,3.5].map(x=>({e:mk(bx(1,2,0.2),EYEM,x,7,FZ+0.08,body,false),h:mk(bx(0.5,0.5,0.06),EYEHL,x-0.25,7.5,FZ+0.21,body,false),x}));
const hl={x:-0.8,y:0.6};// 高光在眼珠里的方向，-1..1
const blush=new THREE.Group();body.add(blush);const BLM=new THREE.MeshBasicMaterial({color:C(0xff8fa0)});
[-4.75,-4.25,4.25,4.75].forEach(x=>mk(bx(0.5,0.5,0.08),BLM,x,5.55,FZ+0.05,blush,false));blush.visible=false;
function arm(side){const a=new THREE.Group();a.position.set(6*side,5,0);body.add(a);const segs=[];
for(let i=0;i<9;i++){const g=new THREE.Group();g.position.x=side*(0.5+i);a.add(g);const v=[];
for(let y=0;y<2;y++)for(let z=0;z<2;z++)v.push([0,y-0.5,z-0.5,y===1?(z===1?TC:LC):(i>=1?SC:BC),jit()]);voxMesh(v,g);g.visible=i<2;segs.push(g)}return{a,segs,side}}
const arms=[arm(-1),arm(1)];
// 手臂节数带回差：连续值要越过半格再多 0.25 才换节数，免得在两个整数之间来回跳（看着像抽动）
function setArm(A,raise,n,az){A.a.rotation.set(0,az,A.side*raise);if(A.k===undefined||Math.abs(n-A.k)>0.75)A.k=Math.round(n);const k=A.k;A.segs.forEach((g,i)=>g.visible=i<k)}
const LX=[-4.5,-2.5,2.5,4.5],LZ=0.5,HIPY=2;
const legs=LX.map(x=>{const g=new THREE.Group();g.position.set(x,HIPY,LZ);body.add(g);voxMesh([[0,-0.5,-0.5,BC,jit()],[0,-0.5,0.5,BC,jit()],[0,-1.5,-0.5,SC,1],[0,-1.5,0.5,0xb04d2b,1]],g);return g});

const P={heart:pattern(['.XX.XX.','XXXXXXX','XXXXXXX','.XXXXX.','..XXX..','...X...'],{X:'#ff4f7a'}),
z:pattern(['XXXXX','...X.','..X..','.X...','XXXXX'],{X:'#9a8f88'}),
note:pattern(['...XXX','...X.X','...X..','...X..','.XXX..','XXXX..','.XX...'],{X:'#ffffff'}),
spark:pattern(['..Y..','..Y..','YYWYY','..Y..','..Y..'],{Y:'#ffd23c',W:'#ffffff'}),
sweat:pattern(['..B.','.BBB','BBWB','BBBB','.BB.'],{B:'#5cc8ff',W:'#ffffff'}),
// 等你批准：像素"!"气泡
bang:pattern(['.KKKKKKK.','KWWWWWWWK','KWWWRWWWK','KWWWRWWWK','KWWWRWWWK','KWWWWWWWK','KWWWRWWWK','KWWWWWWWK','.KKKKKKK.','..KWK....','..KK.....'],{K:'#2b2624',W:'#fff8ea',R:'#e8673c'})};
const capTex={};
// 弹出的飞键帽：空格键原本有 6.25 个键宽，飞出来太宽，改成约 1.75 个键宽并印上 Space
const capW=id=>id==='Space'?25:Math.max(14,Math.round(keys[id].w*14));
// 按住 Shift 时，弹出的键帽显示实际打出的符号
const SHIFTED={Digit1:'!',Digit2:'@',Digit3:'#',Digit4:'$',Digit5:'%',Digit6:'^',Digit7:'&',Digit8:'*',Digit9:'(',Digit0:')',Minus:'_',Equal:'+',BracketLeft:'{',BracketRight:'}',Backslash:'|',Semicolon:':',Quote:'"',Comma:'<',Period:'>',Slash:'?',Backquote:'~'};
// cv：0/false 普通；1/true 焦点在密码框里（一律印"•"）；2 按着 Shift
function getCap(id,cv){const mask=cv===1||cv===true,sh=cv===2&&SHIFTED[id],ck=id+(mask?'•':sh?'⇧':'');if(capTex[ck])return capTex[ck];
const lb=sh?SHIFTED[id]:(id==='Space'?'SPACE':(LEGEND[id]||keys[id].label).toUpperCase()),W=capW(id);
return capTex[ck]=pixCanvas(W,15,x=>{x.fillStyle='#2b2624';x.fillRect(0,0,W,14);x.fillStyle='#d9c9ae';x.fillRect(1,1,W-2,12);x.fillStyle='#fff8ea';x.fillRect(1,1,W-2,10);
x.fillStyle='rgba(0,0,0,0.2)';x.fillRect(1,14,W-1,1);x.fillStyle='#2b2624';if(mask){x.fillRect(Math.floor(W/2)-1,5,3,3);return}
if([...lb].length===1&&FONT5[lb])drawPix(x,FONT5,lb,Math.floor((W-glyphW(FONT5,lb))/2),2,1,1);
else drawPix(x,FONT3,lb,Math.max(1,Math.floor((W-glyphW(FONT3,lb))/2)),3,1,1)})}
const fx=[];
function sprite(tex,x,y,z,sx,sy,life,vy,vx,pop,tint,op=1){const mat=new THREE.SpriteMaterial({map:tex,transparent:true,depthTest:false});if(tint)mat.color=C(tint);const s=new THREE.Sprite(mat);s.renderOrder=10;s.position.set(x,y,z);s.scale.set(sx,sy,1);scene.add(s);
fx.push({o:s,t0:performance.now(),life,y0:y,x0:x,vy,vx,sx,sy,pop,op,kind:'spr',rot:(Math.random()-.5)*0.5})}
function ripple(x,y,z,col,size){const r=new THREE.Mesh(new THREE.RingGeometry(0.95,1.25,4,1),new THREE.MeshBasicMaterial({color:col,transparent:true,opacity:0.9,depthWrite:false,side:THREE.DoubleSide}));
r.rotation.x=-Math.PI/2;r.rotation.z=Math.PI/4;r.position.set(x,y,z);scene.add(r);fx.push({o:r,t0:performance.now(),life:520,kind:'ring',size})}
const dust=[];for(let i=0;i<48;i++){const m=mk(bx(0.34,0.34,0.34),toon(i%3?0xfff3dc:0xf89c6c),0,-9,0,scene,false);m.visible=false;dust.push({m,life:0})}let dI=0;
function puff(x,y,z,n){for(let i=0;i<n;i++){const d=dust[dI++%dust.length];d.m.visible=true;d.m.position.set(x+(Math.random()-.5)*1.5,y+0.2,z+(Math.random()-.5)*1.2);
d.vx=(Math.random()-.5)*7;d.vy=3+Math.random()*4;d.vz=(Math.random()-.5)*4;d.life=0.5+Math.random()*0.2;d.t=0;d.m.scale.setScalar(1)}}
// 干完活了：彩色碎屑（五色方块）
const confetti=[];for(let i=0;i<60;i++){const m=mk(bx(0.42,0.42,0.14),new THREE.MeshBasicMaterial({color:C(PAL[i%5])}),0,-9,0,scene,false);m.visible=false;confetti.push({m,t:0,life:0})}let cI=0;
function confettiBurst(x,y,z,n){for(let i=0;i<n;i++){const d=confetti[cI++%confetti.length];d.m.visible=true;d.m.position.set(x+(Math.random()-.5)*6,y,z+(Math.random()-.5)*2);
d.vx=(Math.random()-.5)*12;d.vy=7+Math.random()*7;d.vz=(Math.random()-.5)*5;d.spin=(Math.random()-.5)*14;d.life=1.3+Math.random()*0.6;d.t=0;d.m.scale.setScalar(1)}}
const st={mode:'kb',x:0,z:0.6,gy:KBY,hy:0,hop:null,stomp:null,taps:[],recent:[],fastUntil:0,yaw:0,yawV:0,yawT:0,roll:0,rollV:0,pitch:0,pitchV:0,sq:0,sqV:0,
aL:0,aLV:0,aR:0,aRV:0,ex:0,exV:0,ey:0,eyV:0,lr:[0,0,0,0],lrV:[0,0,0,0],le:[1,1,1,1],leV:[0,0,0,0],
inten:0,phase:0,ledPh:0,tempo:1.2,ivals:[],combo:0,leg:0,lastKey:-1e9,lastMouse:performance.now(),lastUserKey:-1e9,lastPtr:-1e9,lastCh:null,lastMask:false,
backAt:0,happyAt:-1e9,spinT0:-1e9,spinDur:600,spinAmt:0,pet:false,blinkAt:1500,lookAt:0,look:new THREE.Vector3(3,6,40),mA:0,
px:0,py:KBY,pz:0.6,vx:0,vz:0,pvy:0,flash:0,flashX:0,noteAt:0,sweatAt:0,rate:0,gear:0};
// Claude Code 联动状态：idle / working / waiting；cheerT0 = 最近一次"干完活了"
const cc={state:'idle',cheerT0:-1e9,workNext:0,workT0:0,lastBusy:-1e9,sparkAt:0,burstAt:0};
const CHEER_MS=2800;const cheering=now=>now-cc.cheerT0<CHEER_MS;
let SLEEP_MS=30000;
const SP=()=>1+1.1*st.gear;
const sp=(k,t,K,D,dt)=>{const v=k+'V';st[v]+=(K*(t-st[k])-D*st[v])*dt;st[k]+=st[v]*dt};
const spA=(a,va,i,t,K,D,dt)=>{va[i]+=(K*(t-a[i])-D*va[i])*dt;a[i]+=va[i]*dt};
const keyPt=ch=>new THREE.Vector3(keys[ch].x,KBY,keys[ch].z);
function lightKey(ch,big,mkd){const k=keys[ch];k.glow=1;const bg=big||ch==='Enter'||ch==='Backspace';ripple(k.x,KBY+0.03,k.z,k.gc,bg?Math.max(1.6,k.w*0.45):0.8);st.flash=1;st.flashX=k.x;
sprite(getCap(ch,mkd),k.x+(Math.random()-.5),3.2,k.z,1.9*capW(ch)/14,2.05,950,5.5,(Math.random()-.5)*3,true,0,0.8)}// 飞出来的键帽 80% 不透明
function hopTo(tx,tz,tgy,h,dur,crouch,ch,lg,now,type){st.hop={fx:st.x,fz:st.z,fgy:st.gy,tx,tz,tgy,h,dur,crouch,t0:now,h0:st.hy,ch,mk:st.lastMask,legs:lg,type,lit:false};st.stomp=null}
function goBack(now){st.mode='jump';st.spinT0=now+90;st.spinDur=700;st.spinAmt=Math.PI*2;hopTo(0,-11,0,5.5,700,90,null,[],now,'toBack')}
function wake(now){st.mode='jump';st.sqV+=6;st.blinkAt=now;st.yawT=0;hopTo(0,0.6,KBY,6,650,170,null,[],now,'toKb');sprite(P.spark,st.x+5,st.gy+11,st.z,1.4,1.4,600,2,1)}
const tmpV=new THREE.Vector3();
function nearestLeg(pt){crab.updateMatrixWorld(true);const l=body.worldToLocal(tmpV.copy(pt));let b=0,bd=1e9;LX.forEach((x,i)=>{const d=Math.abs(l.x-x)+0.3*Math.abs(l.z-LZ);if(d<bd){bd=d;b=i}});return b}
function press(ch,now,mkd){const iv=now-st.lastKey;st.lastMask=mkd||0;st.rate=st.rate*0.65+(iv<2000?Math.min(15,1000/Math.max(iv,1)):0)*0.35;
if(iv<900){st.ivals.push(iv);if(st.ivals.length>6)st.ivals.shift();st.tempo=clamp(1000/(st.ivals.reduce((s,v)=>s+v,0)/st.ivals.length)/2,0.8,3.2)}
st.lastKey=now;st.lastCh=ch;st.inten=Math.min(1,st.inten+0.14);st.combo++;st.recent.push(keyPt(ch));if(st.recent.length>4)st.recent.shift();
if(st.mode!=='kb'){lightKey(ch,false,mkd);if(st.mode==='back')wake(now);return}
const k=keys[ch],G_=st.gear,S_=SP(),fast=iv<230||now<st.fastUntil||G_>0.6,TD=170/S_;
if(fast){st.fastUntil=now+420/S_;if(st.hop&&st.hop.ch&&!st.hop.lit){lightKey(st.hop.ch,st.hop.ch==='Space',st.hop.mk);st.hop.lit=true}
lightKey(ch,ch==='Space',mkd);if(ch==='Space'){st.sqV-=5;st.aLV+=6;st.aRV+=6;st.taps.push({t0:now,dur:TD,leg:0,pt:new THREE.Vector3(clamp(st.x-4.5,k.x-k.w*U/2+0.8,k.x+k.w*U/2-0.8),KBY,k.z)},{t0:now,dur:TD,leg:3,pt:new THREE.Vector3(clamp(st.x+4.5,k.x-k.w*U/2+0.8,k.x+k.w*U/2-0.8),KBY,k.z)})}
else{const pt=keyPt(ch);let leg=nearestLeg(pt);st.taps=st.taps.filter(t=>t.leg!==leg);st.taps.push({t0:now,dur:TD,leg,pt});st.sqV-=2.5*(1+0.5*G_);st.rollV+=-Math.sign(LX[leg])*1.2*S_}
if(st.combo%16===0&&st.inten>0.65){st.spinT0=now;st.spinDur=520/S_;st.spinAmt=Math.PI*2*(st.leg^=1?1:-1);for(let i=0;i<4;i++)sprite(P.spark,st.x+(Math.random()-.5)*12,st.gy+6+Math.random()*6,st.z,1.3,1.3,600,2,(Math.random()-.5)*3)}
return}
st.leg^=1;const airNow=!!st.hop;if(st.hop&&st.hop.ch&&!st.hop.lit){lightKey(st.hop.ch,st.hop.ch==='Space',st.hop.mk);st.hop.lit=true}
if(ch==='Space'){hopTo(clamp(st.x,-8,8),clamp(k.z-LZ,-4.6,3.6),KBY,(3.2+st.inten)*(1-0.35*G_),290/S_,airNow?0:60*(1-0.7*G_),ch,[0,3],now,'big');st.yawT=0;return}
const yawT=clamp((k.x-st.x)*0.06,-0.5,0.5)+(st.leg?0.25:-0.25);let best=0,bx_=st.x,bz=st.z,bs=1e9;const cy=Math.cos(yawT),sy=Math.sin(yawT);
LX.forEach((o,i)=>{const wx=o*cy+LZ*sy,wz=-o*sy+LZ*cy,cx=clamp(k.x-wx,-9.2,9.2),cz=clamp(k.z-wz,-4.6,3.6);
const s=Math.hypot(cx-st.x,cz-st.z)+3*Math.hypot(cx+wx-k.x,cz+wz-k.z);if(s<bs){bs=s;best=i;bx_=cx;bz=cz}});
const d=Math.hypot(bx_-st.x,bz-st.z),dx=Math.abs(bx_-st.x),dz=Math.abs(bz-st.z),scut=dx>4.5&&dz<1.3;
st.yawT=scut?Math.sign(bx_-st.x)*0.12:yawT;const j=0.85+Math.random()*0.3;
if(scut)hopTo(bx_,bz,KBY,0.45,clamp(dx*28,150,300)/S_,0,ch,[best],now,'scut');
else hopTo(bx_,bz,KBY,(clamp(0.9+d*0.2,0.9,2.4)+0.6*st.inten)*j*(1-0.45*G_),clamp(140+d*22,140,280)*(0.92+Math.random()*0.16)/S_,airNow?0:45*(1-0.7*G_),ch,[best],now,'hop')}
function land(H,now){const big=H.type==='big'||H.type==='toKb'||H.type==='toBack';st.sqV-=big?11:6+4*st.inten;puff(st.x,st.gy,st.z+1,big?8:3);
if(H.type==='toBack'){st.mode='back';st.backAt=now;st.yawT=0;return}
if(H.type==='toKb'){st.mode='kb';st.aLV+=8;st.aRV+=8;st.happyAt=now;st.lastKey=Math.max(st.lastKey,now-1500);return}
if(!H.ch)return;const k=keys[H.ch];
const pts=H.ch==='Space'?[new THREE.Vector3(clamp(st.x-4.5,k.x-k.w*U/2+0.8,k.x+k.w*U/2-0.8),KBY,k.z),new THREE.Vector3(clamp(st.x+4.5,k.x-k.w*U/2+0.8,k.x+k.w*U/2-0.8),KBY,k.z)]:[keyPt(H.ch)];
st.stomp={t0:now,legs:H.legs,pts};if(!H.lit)lightKey(H.ch,H.ch==='Space',H.mk);
if(H.ch==='Space'){st.aLV+=8;st.aRV+=8;st.happyAt=now;for(let i=0;i<3;i++)sprite(P.spark,st.x+(Math.random()-.5)*10,st.gy+5+Math.random()*5,st.z,1.3,1.3,600,2,(Math.random()-.5)*3)}}
// 鼠标模型像镜子里的你：你往右推它也往（屏幕）右走；你往前推（光标往上），面对着你的螃蟹也把鼠标往它前面推，也就是朝你这边（+z）。
// 宿主送来的是物理像素位移：先按缩放比例换成逻辑像素，单次位移再限个幅，鼠标模型不会一下子甩到头
function mouseMove(dx,dy,now){const k=0.02/(window.devicePixelRatio||1);st.lastMouse=now;mo.x=clamp(mo.x+clamp(dx*k,-0.35,0.35),-1.5,1.5);mo.z=clamp(mo.z-clamp(dy*k,-0.3,0.3),-1.3,1.3);if(st.mode==='back')wake(now)}
function mouseClick(b,now){mouseMove(0,0,now);const B=mBtn[b];B.glow=1;mo.press=1;ripple(MS.position.x,0.05,MS.position.z,B.gc,1.7);st.sqV-=2.5}
function setCaps(on,flip,now){capsOn=on;capsLed.material.color.copy(on?CAPSC:CAPSOFF);if(!flip)return;capsT0=now;const k=keys.CapsLock;
ripple(k.x,KBY+0.03,k.z,on?0x9dff5c:0xbbbbbb,2.4);ripple(capsLed.position.x,Math.max(KBY,capsLed.position.y)+0.08,capsLed.position.z,on?0x9dff5c:0xbbbbbb,0.9);
sprite(bigGlyph(on?'A':'a',on?'#9dff5c':'#e6d8bf'),k.x+0.6,4.6,k.z+0.6,2.6,2.9,1300,3.2,0.4,true);if(on){st.sqV+=5;for(let i=0;i<2;i++)sprite(P.spark,k.x+(Math.random()-.5)*3,4+Math.random()*2,k.z,1.2,1.2,600,2,(Math.random()-.5)*2)}}
function pat(now){st.sqV-=7;st.happyAt=now;for(let i=0;i<3;i++)sprite(P.heart,st.x+(Math.random()-.5)*6,st.gy+12,st.z,1.6,1.4,1000,4,(Math.random()-.5)*2)}

// ---- 彩蛋：点一下小 C，它在键盘上一个键一个键敲出 I LOVE YOU，头顶蹦出对应的大号像素字；敲完欢呼、撒爱心 ----
const LOVE=[['KeyI','I'],['Space',' '],['KeyL','L'],['KeyO','O'],['KeyV','V'],['KeyE','E'],['Space',' '],['KeyY','Y'],['KeyO','O'],['KeyU','U']];
const LOVE_X=0,LOVE_Y=15.8,LOVE_Z=1,LOVE_GAP=2.95;
const glyphTex={};
// 大号像素字：字形二值化，外面一圈深色描边，每列最上面一颗像素提亮当高光
function bigGlyph(ch,col){const k=ch+col;if(glyphTex[k])return glyphTex[k];const W=16,H=18,t=document.createElement('canvas');t.width=W;t.height=H;const c=t.getContext('2d');
c.font='bold 16px monospace';c.textAlign='center';c.textBaseline='middle';c.fillStyle='#000';c.fillText(ch,W/2,H/2+1);
const d=c.getImageData(0,0,W,H).data,on=(i,j)=>i>=0&&j>=0&&i<W&&j<H&&d[(j*W+i)*4+3]>110;
return glyphTex[k]=pixCanvas(W,H,x=>{x.fillStyle='#2b2624';for(let j=0;j<H;j++)for(let i=0;i<W;i++)if(!on(i,j)){let n=false;for(let b=-1;b<=1&&!n;b++)for(let a=-1;a<=1;a++)if(on(i+a,j+b)){n=true;break}if(n)x.fillRect(i,j,1,1)}
x.fillStyle=col;for(let j=0;j<H;j++)for(let i=0;i<W;i++)if(on(i,j))x.fillRect(i,j,1,1);
x.fillStyle='rgba(255,255,255,0.6)';for(let i=0;i<W;i++)for(let j=0;j<H;j++)if(on(i,j)){x.fillRect(i,j,1,1);break}})}
const love={on:false,i:0,next:0,end:0,fly:0,letters:[]};
function startLove(now){if(love.on)return;love.letters.forEach(L=>{scene.remove(L.s);L.s.material.dispose()});love.letters=[];
love.on=true;love.i=0;love.fly=0;love.end=0;love.next=now+(st.mode==='back'?800:300);if(st.mode==='back')wake(now)}
function loveTick(now){
if(love.on&&now>=love.next&&st.mode!=='jump'){const [code,ch]=LOVE[love.i];st.lastUserKey=now;press(code,now,false);
if(ch!==' '){const col=love.i>=2&&love.i<=5?'#ff4f7a':'#ff7a52',s=new THREE.Sprite(new THREE.SpriteMaterial({map:bigGlyph(ch,col),transparent:true,depthTest:false}));s.renderOrder=12;scene.add(s);
love.letters.push({s,i:love.i,t0:now});const lx=LOVE_X+(love.i-4.5)*LOVE_GAP;for(let k=0;k<2;k++)sprite(P.spark,lx+(Math.random()-.5)*3.2,LOVE_Y+(Math.random()-.5)*2.4,LOVE_Z+0.5,1.0,1.0,500,1.5,(Math.random()-.5)*2)}
love.i++;if(love.i>=LOVE.length){love.on=false;love.end=now+350}else love.next=now+(ch===' '||LOVE[love.i][1]===' '?340:260)}
// 敲完：欢呼（双钳高举、彩色碎屑）+ 一圈爱心从字上飞出来
if(love.end&&now>=love.end){love.end=0;cc.cheerT0=now;cc.burstAt=0;st.happyAt=now;love.fly=now+2300;
for(let k=0;k<14;k++)sprite(P.heart,LOVE_X+(Math.random()-.5)*28,LOVE_Y+(Math.random()-.5)*1.5,LOVE_Z+0.5,1.8,1.6,1400,3+Math.random()*4,(Math.random()-.5)*6)}
// 字的动画：蹦出来先放大到 1.35 再回弹；之后按像素台阶上下浮动；最后往上飘走淡出
for(let n=love.letters.length-1;n>=0;n--){const L=love.letters[n],a=now-L.t0,k=a<110?0.3+a/110*1.05:a<260?1.35-(a-110)/150*0.35:1;
let y=LOVE_Y+Math.round(Math.sin(now*0.006+L.i*0.9)*2)*0.12,op=1;
if(love.fly&&now>love.fly){const f=(now-love.fly)/700;y+=f*f*7;op=1-f;if(f>=1){scene.remove(L.s);L.s.material.dispose();love.letters.splice(n,1);continue}}
L.s.position.set(LOVE_X+(L.i-4.5)*LOVE_GAP,y,LOVE_Z);L.s.scale.set(2.8*k,3.15*k,1);L.s.material.opacity=op}
if(love.fly&&!love.letters.length)love.fly=0}

// ---- AI 额度（只有自用版：宿主第一次推送 quota 时才搭出来，家用版不推就没有） ----
// 进度长在键盘外壳上：朝用户那条顶边壳板（掉头后 F 键外侧）往前加宽 RB=5，做成往下斜 10° 的斜边（和外壳同色同宽，前沿约 0.2 高），
// 斜面上嵌一条浅色面板，4 个 AI 各占一格（A / B / Codex / Antigravity）。原来的彩色灯带拆掉（led 置空，ledTick 整段不跑）。
// 每格（Galin 选的"LED 灯格"，12-12 v4 排法）：最上面一排高高的小方块灯占满整格宽 = 5 小时额度剩余（主条），下面一排矮的同样满宽 = 本周额度剩余，一格 10%，从左往右亮；
// 最下面一行体素字：「A  52      98」= 字母（米白）、5 小时剩余%（和主条同色）、靠右小一号的本周剩余%（和细条同色）。
// 亮的是剩下的，暗的是同色底槽（整排一直看得见）；剩 20% 以下那排灯和数字变红、约 0.5 秒一闪；旧数据（宿主标 s:1）褪成灰调；不知道就整排灰、数字写"?"。
// 全是 3D 几何体（实例化小方块），跟着透视走、边缘由 WebGL 抗锯齿，不用贴图，所以缩放多少都不会因为贴图重采样发糊。
// 圆环在斜面上会变椭圆，所以用横排灯。
FONT3['?']='##.|..#|.#.|...|.#.';
const RLOW=0.2,RBG='#120f0e',RB=5.0,CHA=10*Math.PI/180,QYB=1.1,QYF=QYB-RB*Math.tan(CHA),QSL=RB/Math.cos(CHA),QGW=(KW-1.0)/4,NSEG=10;
const rgbMix=(a,b,k)=>'#'+new THREE.Color(a).lerp(new THREE.Color(b),k).getHexString();
const ringStale=h=>rgbMix(h,0x8a8480,0.75);
let ext=null,kbFront=KD/2,ringBlink=false,ringHover=-1,qSlope=null;const rings=[];
const QVM=new THREE.MeshBasicMaterial({color:0xffffff});// 灯和字共用，颜色放在实例上
// 一格里的尺寸（斜面坐标：x 横向，z 顺着斜面朝用户）
const QTOP=0.48,Q5D=1.55,QGAP=0.2,QWD=0.55,QNT=QTOP+Q5D+QGAP+QWD+0.33;// 两排灯（满宽），字母 + 数字那行从 QNT 开始
const LW=0.3,LH=0.36,DW=0.18,DH=0.3,VT=0.07;// 字母体素 0.3×0.36，数字体素 0.18×0.3（顺斜面拉长一点，抵消透视压扁）
function buildExt(n){ext=new THREE.Group();KB.add(ext);
if(led){KB.remove(led);led.material.dispose();led.dispose&&led.dispose();led=null}
// 加宽的壳板：截面是往前斜下去的梯形，沿 x 拉伸，和键盘外壳同色、同宽，接在原来的前沿上
const sh=new THREE.Shape();sh.moveTo(KD/2-0.02,0);sh.lineTo(KD/2+RB,0);sh.lineTo(KD/2+RB,QYF);sh.lineTo(KD/2-0.02,QYB);sh.lineTo(KD/2-0.02,0);
const g=new THREE.ExtrudeGeometry(sh,{depth:KW,bevelEnabled:false});g.rotateY(-Math.PI/2);g.translate(KW/2,0,0);mk(g,toon(0x37302e),0,0,0,ext);
// 斜面坐标系：原点在斜边上沿中点，x 横向，z 顺着斜面往下（朝用户），y 是斜面法线
qSlope=new THREE.Group();qSlope.position.set(0,QYB,KD/2);qSlope.rotation.x=CHA;ext.add(qSlope);
mk(bx(KW-0.6,0.05,QSL-0.36),toon(0x4a423f),0,0.025,QSL/2,qSlope,false);// 和顶面一样的浅色嵌板
kbFront=KD/2+RB;cabReset();
const QIN=0.45,segW=(QGW-2*QIN-0.1*(NSEG-1))/NSEG;// 灯排左右各留 QIN（凹槽边 0.15 + 0.3）
for(let i=0;i<n;i++){const x=(i-(n-1)/2)*QGW,x0=x-QGW/2+QIN;
mk(bx(QGW-0.3,0.03,QSL-0.7),toon(0x1c1817),x,0.06,QSL/2,qSlope,false);// 每格一块深色凹槽
const hp=new THREE.Mesh(new THREE.PlaneGeometry(QGW,QSL-0.36),new THREE.MeshBasicMaterial());hp.rotation.x=-Math.PI/2;hp.position.set(x,0.14,QSL/2);hp.visible=false;hp.userData.ring=i;qSlope.add(hp);// 悬停检测用，不画
const bx0=x0;
const seg=[[QTOP,Q5D],[QTOP+Q5D+QGAP,QWD]].map(([z,d])=>{const im=new THREE.InstancedMesh(bx(segW,0.06,d),QVM,NSEG),m=new THREE.Matrix4();
for(let k=0;k<NSEG;k++){m.makeTranslation(bx0+segW/2+k*(segW+0.1),0.1,z+d/2);im.setMatrixAt(k,m);im.setColorAt(k,C(0x2a2422))}
im.instanceMatrix.needsUpdate=true;im.castShadow=false;qSlope.add(im);return im});
rings.push({i,x,x0,xr:x+QGW/2-QIN,seg,tx:null,tk:'',q:null,low:false,cols:null})}}
// 体素字：一格里的字母 + 两个数字，合成一个实例化网格；内容或颜色变了才重搭
const VOXG=new THREE.BoxGeometry(1,VT,1);
function voxText(Rg,items){const shape=JSON.stringify(items.map(it=>[it.s,it.x,it.z,it.w,it.h])),cells=[];
for(const it of items){let cx=it.x;for(const ch of it.s){const g=FONT3[ch]||FONT3['?'],rows=g.split('|');
rows.forEach((r,j)=>{for(let k=0;k<r.length;k++)if(r[k]==='#')cells.push([cx+(k+0.5)*it.w,it.z+(j+0.5)*it.h,it.w,it.h,it.c])});cx+=(rows[0].length+1)*it.w}}
const c=new THREE.Color();
if(shape!==Rg.tk||!Rg.tx||cells.length>Rg.tx.instanceMatrix.count){// 字变了才重搭（闪红只改颜色）
if(Rg.tx){qSlope.remove(Rg.tx);Rg.tx.dispose&&Rg.tx.dispose()}Rg.tk=shape;
const im=new THREE.InstancedMesh(VOXG,QVM,Math.max(1,cells.length)),m=new THREE.Matrix4();
cells.forEach(([x,z,w,h],k)=>{m.makeScale(w,1,h).setPosition(x,0.1,z);im.setMatrixAt(k,m)});im.instanceMatrix.needsUpdate=true;im.castShadow=false;qSlope.add(im);Rg.tx=im}
const im=Rg.tx;im.count=cells.length;cells.forEach((cl,k)=>im.setColorAt(k,c.set(cl[4]).convertSRGBToLinear()));if(im.instanceColor)im.instanceColor.needsUpdate=true}
const strW=(s,w)=>{let n=0;[...s].forEach((ch,i)=>{const g=FONT3[ch]||FONT3['?'];n+=g.split('|')[0].length+(i?1:0)});return n*w};
// 颜色：o/oT = 5 小时亮/底槽，i/iT = 本周亮/底槽（浅一号）。旧数据整个褪成灰调
function ringCols(Rg){if(Rg.cols)return Rg.cols;const q=Rg.q,b=q.s?ringStale(q.c):q.c,inn=rgbMix(b,0xffffff,0.42);
return Rg.cols={o:b,oT:rgbMix(RBG,b,0.32),i:inn,iT:rgbMix(RBG,inn,0.26)}}
function drawRing(Rg){const q=Rg.q,K=ringCols(Rg),lowOn=!q.s,red=ringBlink?'#b8403e':'#ff3b3b',c=new THREE.Color();
const rowC=[];
[[q.h,K.o,K.oT],[q.w,K.i,K.iT]].forEach(([f,lit,trk],r)=>{const im=Rg.seg[r],on=f==null?0:f<=0?0:Math.max(1,Math.round(f*NSEG)),lo=lowOn&&f!=null&&f<RLOW;
for(let k=0;k<NSEG;k++){c.set(f==null?'#3a3432':k<on?(lo?red:lit):(lo?'#4a1e1c':trk));c.convertSRGBToLinear();im.setColorAt(k,c)}im.instanceColor.needsUpdate=true;
rowC.push(f==null||q.s?'#9a8f88':lo?red:lit)});
const pct=f=>f==null?'?':String(Math.round(f*100)),s5=pct(q.h),sw=pct(q.w),SW=0.82;// 本周的字缩到 82%，底边对齐
const LWD=DW*1.12,lx=Rg.x0+strW(q.l,LWD)+0.5;// 字母和 5 小时数字一样高，中间空约 2.5 个体素
voxText(Rg,[{s:q.l,x:Rg.x0,z:QNT,w:LWD,h:DH,c:q.h==null&&q.w==null?'#8a8480':q.s?'#a39b95':'#efe4d2'},
{s:s5,x:lx,z:QNT,w:LWD,h:DH,c:rowC[0]},{s:sw,x:Rg.xr-strW(sw,DW*SW),z:QNT+5*DH*(1-SW),w:DW*SW,h:DH*SW,c:rowC[1]}])}
function setQuota(list){if(!Array.isArray(list)||!list.length)return;if(!ext){buildExt(list.length);measure()}
list.slice(0,rings.length).forEach((q,i)=>{const Rg=rings[i];Rg.q=q;Rg.low=!q.s&&((q.h!=null&&q.h<RLOW)||(q.w!=null&&q.w<RLOW));Rg.cols=null;drawRing(Rg)})}
function ringTick(now){if(!rings.length)return;const b=Math.floor(now/480)%2===1;if(b===ringBlink)return;ringBlink=b;rings.forEach(Rg=>{if(Rg.low&&Rg.q)drawRing(Rg)})}
function quotaRelayout(){}// 几何体跟着透视走，换尺寸不用重算

// ---- 光标与命中检测（坐标由宿主推送，u/v 是相对窗口的 0..1，可以超出） ----
const ray=new THREE.Raycaster(),ndc=new THREE.Vector2(),gazeP=new THREE.Plane(new THREE.Vector3(0,1,0),-4),gaze=new THREE.Vector3();let hasPtr=false,curIn=false,hitKind=-1,curU=0.5,curV=0.5;const eyeP=new THREE.Vector3();
function setPtr(u,v){ndc.set(u*2-1,-(v*2-1));ray.setFromCamera(ndc,cam);hasPtr=!!ray.ray.intersectPlane(gazeP,gaze)}
// 0 = 空白（鼠标穿透），1 = 螃蟹（可以摸），2 = 键盘 / 鼠标模型
function pick(){ray.setFromCamera(ndc,cam);const h=ray.intersectObjects([crab,KB,MS],true);if(!h.length)return null;
let o=h[0].object,kind=2,code=null,mouse=false,ring=-1;for(let p=o;p;p=p.parent){if(p===crab)kind=1;if(p===MS)mouse=true;if(p.userData&&p.userData.ch)code=p.userData.ch;if(p.userData&&p.userData.ring!==undefined)ring=p.userData.ring}return{kind,code,mouse,ring}}
function hitTest(){let k=0,r=-1;if(curIn&&!GHOST){const p=pick();k=p?p.kind:0;r=p&&k!==1?p.ring:-1}st.pet=k===1;if(k!==hitKind){hitKind=k;send({t:'hit',v:k})}
// 光标停在额度圆环上：告诉宿主是第几个，宿主在光标旁弹小窗显示详情
if(r!==ringHover){ringHover=r;send({t:'ring',i:r})}}

// ---- 减少遮挡（宿主决定，这里只负责显示） ----
// 淡出（幽灵）：光标靠近、或者身后的画面在变（宿主判断），整体淡到 GHOST_A（默认 30%，和用户透明度相乘后就是这个数），
// 命中检测关掉（宿主同时让窗口整个点穿）。淡出 0.14 秒；身后静止后的恢复慢一点（宿主发 slow，0.9 秒）。
// 贴边：整幅画面在窗口里平移，超出窗口的部分自然被裁掉（藏到任务栏后面 / 缩进屏幕边缘），窗口本身始终完整落在一块屏幕里。
// 外框：键盘 + 鼠标 + 螃蟹在窗口里占的范围（0..1），宿主拿它算贴边位置和"靠近"的范围。
let GHOST=false,USER_OP=1,GHOST_A=0.3,OP_T='.14s';
function applyOp(){stage.style.opacity=GHOST?String(Math.min(1,GHOST_A/USER_OP)):''}
let TR_OP='opacity .14s linear',TR_MOVE='transform .24s cubic-bezier(.2,.8,.3,1),opacity .14s linear';
function setOpT(t){if(t===OP_T)return;OP_T=t;const moving=stage.style.transition.indexOf('transform')>=0;TR_OP=`opacity ${t} linear`;TR_MOVE=`transform .24s cubic-bezier(.2,.8,.3,1),opacity ${t} linear`;stage.style.transition=moving?TR_MOVE:TR_OP}
stage.style.transition=TR_OP;
const tr=(x,y)=>Math.abs(x)<1e-4&&Math.abs(y)<1e-4?"none":`translate(${(x*100).toFixed(3)}%,${(y*100).toFixed(3)}%)`;// 不贴边时不留 transform，免得多一层合成
const _bx=new THREE.Box3(),_bv=new THREE.Vector3();
function measure(){scene.updateMatrixWorld(true);cam.updateMatrixWorld();let l=9,t=9,r=-9,b=-9;
for(const o of [KB,MS,crab]){_bx.setFromObject(o);if(_bx.isEmpty())continue;for(let i=0;i<8;i++){_bv.set(i&1?_bx.max.x:_bx.min.x,i&2?_bx.max.y:_bx.min.y,i&4?_bx.max.z:_bx.min.z).project(cam);const u=(_bv.x+1)/2,v=(1-_bv.y)/2;l=Math.min(l,u);r=Math.max(r,u);t=Math.min(t,v);b=Math.max(b,v)}}
for(const p of cab.p){_bv.copy(p).project(cam);const u=(_bv.x+1)/2,v=(1-_bv.y)/2;l=Math.min(l,u);r=Math.max(r,u);t=Math.min(t,v);b=Math.max(b,v)}// 鼠标线
if(r>l&&b>t)send({t:'box',l:clamp(l,0,1),top:clamp(t,0,1),r:clamp(r,0,1),b:clamp(b,0,1)})}

// ---- Claude Code 状态 ----
function setState(s,cheer){const now=performance.now();if(s==='working'&&cc.state!=='working'){cc.workT0=now;cc.workNext=now+200}
cc.state=s==='working'||s==='waiting'?s:'idle';cc.lastBusy=now;
if(cheer){cc.cheerT0=now;cc.burstAt=0;if(st.mode==='back')wake(now);else{st.sqV+=8;st.aLV+=10;st.aRV+=10}}
else if(cc.state!=='idle'&&st.mode==='back')wake(now)}

// ---- 宿主消息 ----
function onHost(m){const now=performance.now();switch(m.t){
case 'key':if(keys[m.c]){st.lastUserKey=now;press(m.c,now,m.m?1:(m.s?2:0))}break;
case 'mm':if(!st.pet)mouseMove(m.dx,m.dy,now);break;
case 'cur':curIn=!!m.in;curU=m.u;curV=m.v;setPtr(m.u,m.v);st.lastPtr=now;break;
case 'click':mouseClick(m.b===1?1:0,now);break;
case 'wheel':mouseMove(0,0,now);mWheel.rotation.x+=0.8*(m.d<0?-1:1);break;
case 'tap':{setPtr(m.u,m.v);const p=pick();if(!p)break;
if(p.kind===1){pat(now);startLove(now)}else if(p.code&&m.b===0){st.lastUserKey=now;press(p.code,now,!!m.m)}else if(p.mouse)mouseClick(m.b===1?1:0,now);break}
case 'state':cc.fam=Array.isArray(m.w)?m.w.filter(f=>f==='claude'||f==='codex'||f==='ag'):[];setState(m.s,!!m.cheer);break;
case 'caps':setCaps(!!m.on,!!m.flip,now);break;
case 'quota':setQuota(m.q);break;
case 'ghost':if(typeof m.a==='number')GHOST_A=clamp(m.a,0.05,1);setOpT(!m.on&&m.slow?'.9s':'.14s');GHOST=!!m.on;applyOp();if(GHOST)hitTest();break;
// 贴边位移：a = 要动画；fx/fy = 动画起点（窗口同时挪了位置时，先瞬移到等效的起点，画面不跳）
case 'dock':if(m.a&&typeof m.fx==='number'){stage.style.transition=TR_OP;stage.style.transform=tr(m.fx,m.fy);void stage.offsetWidth}
stage.style.transition=m.a?TR_MOVE:TR_OP;stage.style.transform=tr(m.x||0,m.y||0);break;
case 'measure':measure();break;
case 'cfg':if(typeof m.motion==='string')MOTION=m.motion;if(typeof m.sharp==='boolean'&&m.sharp!==SHARP){SHARP=m.sharp;fit()}if(typeof m.sleepMs==='number')SLEEP_MS=m.sleepMs;if(typeof m.fps==='number')FPS=Math.max(0,m.fps);if(typeof m.lite==='boolean'&&m.lite!==LITE){LITE=m.lite;fit()}if(typeof m.opacity==='number'){USER_OP=clamp(m.opacity,0.2,1);R.domElement.style.opacity=String(USER_OP);applyOp()}if(m.hand){const h=m.hand==='left'?-1:1;if(h!==HS){HS=h;MSX=-HS;MS.position.x=MH.x*MSX;kbCable.scale.x=-MSX;cabReset();placeCam();measure();quotaRelayout()}}break}}
if(host)host.addEventListener('message',e=>{try{onHost(typeof e.data==='string'?JSON.parse(e.data):e.data)}catch(err){}});
else{// 普通浏览器里打开时的调试替身：页面自己的键鼠代替全局钩子
const uv=e=>({u:e.clientX/innerWidth,v:e.clientY/innerHeight});let lx=null,ly=null;
document.addEventListener('keydown',e=>{if(keys[e.code]){e.preventDefault();onHost({t:'key',c:e.code})}});
document.addEventListener('pointermove',e=>{if(window.__noShim)return;onHost({t:'cur',in:true,...uv(e)});if(lx!==null&&!st.pet&&!hitKind)onHost({t:'mm',dx:e.clientX-lx,dy:e.clientY-ly});lx=e.clientX;ly=e.clientY});
document.addEventListener('pointerleave',()=>!window.__noShim&&onHost({t:'cur',in:false,u:-1,v:-1}));
document.addEventListener('pointerdown',e=>onHost({t:'tap',b:e.button===2?1:0,...uv(e)}));
document.addEventListener('contextmenu',e=>e.preventDefault())}
window.__pet={setState,onHost,st,cc,eyes,hl,cam,scene,arms,startLove,love,getCap,setQuota,rings,quotaRelayout,renderer:R,calm,frameGap,measure,ghost:()=>GHOST,cab,mo,MS,cabTick};

// ---- 头顶小标：星芒只代表 Claude；Codex、Antigravity 在干活时在旁边并排出现各自的小标（宿主 state 消息里的 w = 在干活的家） ----
// 12-13 第二版（Galin 定）：Claude 星芒、Codex「>_」、Antigravity 用 Gemini 的四角星。三个标统一规格：
//   16×16 像素画布、同一个精灵大小（2.6）；亮着的部分都落在 12×11~12 的外框里（第 2~13 列，最底下一行都是第 13 行），亮像素都在 40~56 个；
//   统一画法：外面一圈深色描边（8 邻接），每一颗上面没有亮像素的格子提亮当顶部高光（跟"I LOVE YOU"大字、额度格同一种画法）。
//   颜色沿用额度格：Claude 橙 #e8673c、Codex 青 #4cc9f0、Antigravity 绿 #3ddc97。
// 动效各管各的，周期错开（星芒 1.3 秒一圈、Codex 光标 1 秒 / 扫光 2 秒、四角星 2.2 秒），不会完全同步：
//   Claude：照旧按字符 · ✢ ✳ ✶ ✻ ✽ 换着转圈；
//   Codex：「>」常亮，「_」像终端光标 1 秒一闪（灭时降到约 35% 亮度，不整个消失）；外加 2 秒一次、按整像素挪的斜向扫光（对应 Codex 的闪光文字）；
//   Gemini 四角星：2.2 秒一轮呼吸——四个尖角一格一格伸长，伸到最长时中心亮一下、右上闪出一个小像素星点，再收回、略收短一格、回到平时。不转、不换形，跟星芒的"换字符转圈"分开。
const BK='#2b2624',HI=c=>rgbMix(c,0xffffff,0.42);
// mask(i,j) 返回这一格的类别字符（空串 = 不亮）；colOf(类别, i, j, 是否顶部高光) 返回颜色
function badgeTex(mask,colOf){const on=(i,j)=>i>=0&&j>=0&&i<16&&j<16&&!!mask(i,j);return pixCanvas(16,16,x=>{
x.fillStyle=BK;for(let j=0;j<16;j++)for(let i=0;i<16;i++)if(!on(i,j)){let n=false;for(let b=-1;b<=1&&!n;b++)for(let a=-1;a<=1;a++)if(on(i+a,j+b)){n=true;break}if(n)x.fillRect(i,j,1,1)}
for(let j=0;j<16;j++)for(let i=0;i<16;i++){const c=on(i,j)&&mask(i,j);if(!c)continue;x.fillStyle=colOf(c,i,j,!on(i,j-1));x.fillRect(i,j,1,1)}})}
const rowsMask=rows=>(i,j)=>{const c=(rows[j]||'')[i];return c&&c!=='.'?c:''};
// Claude 星芒：还是系统字体的 · ✢ ✳ ✶ ✻ ✽（15px 粗体，跟原来同一个取像素的办法），只是加上描边和顶部高光
function glyphMask(ch){const t=document.createElement('canvas');t.width=t.height=20;const c=t.getContext('2d');c.font='bold 15px monospace';c.textAlign='center';c.textBaseline='middle';c.fillStyle='#000';c.fillText(ch,10,10.5);
const d=c.getImageData(0,0,20,20).data;return (i,j)=>d[((j+2)*20+i+2)*4+3]>110?'C':''}
const CL='#e8673c',SPIN=['·','✢','✳','✶','✻','✽'].map(g=>badgeTex(glyphMask(g),(c,i,j,top)=>top?HI(CL):CL)),SEQ=[0,1,2,3,4,5,4,3,2,1];
const spinS=new THREE.Sprite(new THREE.SpriteMaterial({map:SPIN[0],transparent:true,depthTest:false}));spinS.renderOrder=11;spinS.scale.set(2.6,2.6,1);spinS.visible=false;scene.add(spinS);
cc.fam=[];
// Codex「>_」：> 是 3 格宽的斜笔画（斜着看约 2 格粗，跟星芒笔画一样），占第 3~13 行；_ 在右下第 12~13 行。亮像素 43 个
const CODEX_ROWS=['','','',
'..PPP...........','...PPP..........','....PPP.........','.....PPP........','......PPP.......','.......PPP......',
'......PPP.......','.....PPP........','....PPP.........','...PPP...UUUUU..','..PPP....UUUUU..'];
const CX='#4cc9f0',CX_DIM=rgbMix(CX,BK,0.65)/* 光标灭：约 35% 亮度 */,CURSOR_MS=1000,SWEEP_N=30,SWEEP_MS=900,SWEEP_CYCLE=2000;
const codexTexes={};
// band：扫光亮带的位置（整数，按 i + 0.6j 斜着量；null = 不扫）；cur：光标亮不亮
function codexTex(band,cur){const k=band+'|'+cur;if(codexTexes[k])return codexTexes[k];
return codexTexes[k]=badgeTex(rowsMask(CODEX_ROWS),(c,i,j,top)=>{let h=c==='U'&&!cur?CX_DIM:CX;if(top)h=c==='U'&&!cur?rgbMix(HI(CX),BK,0.65):HI(CX);
if(band!=null){const d=Math.abs(i+j*0.6-band);if(d<2.2)h=rgbMix(h,0xffffff,d<1.1?0.85:0.45)}return h})}
// Gemini 四角星：中心 2×2，四个尖角 2 格宽，两边往里凹（越靠中心越宽）。上下左右完全对称（转置也对称）。
// 三档尖角长度：1 = 收短（48 颗，第 3~12 行）、2 = 平时（56 颗，第 2~13 行，外框 12×12，跟星芒一样大）、3 = 伸到最长（64 颗，第 1~14 行，四个尖角各多出一格）
const GEM_HALF={1:['','','','.......##.......','.......##.......','......####......','.....######.....','...##########...'],
2:['','','.......##.......','.......##.......','.......##.......','......####......','.....######.....','..############..'],
3:['','.......##.......','.......##.......','.......##.......','.......##.......','......####......','.....######.....','.##############.']};
const GEM='#3ddc97',GEM_CORE='#8ff0c4',GEM_FLASH='#eafff4',GEM_TWINKLE=['','plus','dot'];
const gemTexes={};
// lv：尖角长度档；flash：中心亮一下；tw：右上的小星点（'' / 'plus' 五颗十字 / 'dot' 一颗）
function gemTex(lv,flash,tw){const k=lv+'|'+flash+'|'+tw;if(gemTexes[k])return gemTexes[k];const H=GEM_HALF[lv],rows=H.concat(H.slice().reverse());
const twk=(i,j)=>tw==='plus'?(i===13&&j>=2&&j<=4)||(j===3&&i>=12&&i<=14):tw==='dot'?i===13&&j===3:false;
const mask=(i,j)=>twk(i,j)?'T':rowsMask(rows)(i,j);
return gemTexes[k]=badgeTex(mask,(c,i,j,top)=>{if(c==='T')return i===13&&j===3?GEM_FLASH:HI(GEM);
const dc=Math.abs(i-7.5)+Math.abs(j-7.5);if(flash&&dc<=3)return dc<=1?GEM_FLASH:rgbMix(GEM_FLASH,GEM,0.45);if(dc<=1)return GEM_CORE;return top?HI(GEM):GEM})}
// 一轮 2.2 秒的时间表（毫秒）：平时 → 伸长 → 最长（中心闪、星点先十字后一颗）→ 回平时 → 收短一格 → 回平时
const BREATH_MS=2200,BREATH=[[0,2,0,''],[600,3,0,''],[700,3,1,'plus'],[880,3,1,'dot'],[1000,3,0,''],[1100,2,0,''],[1250,1,0,''],[1550,2,0,'']];
function gemAt(t){let s=BREATH[0];for(const b of BREATH)if(t>=b[0])s=b;return gemTex(s[1],s[2],s[3])}
const badgeS={};['codex','ag'].forEach(f=>{const s=new THREE.Sprite(new THREE.SpriteMaterial({map:f==='codex'?codexTex(null,true):gemTex(2,0,''),transparent:true,depthTest:false}));s.renderOrder=11;s.scale.set(2.6,2.6,1);s.visible=false;scene.add(s);badgeS[f]=s});
// 每帧：排好在干活的几家（claude / codex / ag 固定顺序，居中并排、间距相等、底边对齐），换上各自这一刻的帧
// 起点错开：Codex 扫光比光标晚 250ms 起，四角星的一轮比扫光晚 700ms 起，开场不会三个一起动
function codexAt(now){const t=(now+1750)%SWEEP_CYCLE,cur=now%CURSOR_MS<CURSOR_MS/2;return codexTex(t<SWEEP_MS?-3+Math.min(SWEEP_N-1,Math.floor(t/SWEEP_MS*SWEEP_N)):null,cur)}
function badgeTick(now,show){const fam=cc.fam.length?cc.fam:['claude'],list=show?fam:[],GAP=3.0,y=st.gy+st.hy+14.2;
spinS.visible=list.includes('claude');
list.forEach((f,i)=>{const x=st.x+(i-(list.length-1)/2)*GAP;if(f==='claude'){spinS.position.set(x,y,st.z);return}const s=badgeS[f];if(s)s.position.set(x,y,st.z)});
for(const f of ['codex','ag']){const s=badgeS[f],on=list.includes(f);s.visible=on;if(!on)continue;
s.material.map=f==='codex'?codexAt(now):gemAt((now+1500)%BREATH_MS)}}
Object.assign(window.__pet,{badgeS,spinS,SPIN,codexTex,codexAt,gemTex,gemAt,BREATH_MS});
const bangS=new THREE.Sprite(new THREE.SpriteMaterial({map:P.bang,transparent:true,depthTest:false}));bangS.renderOrder=11;bangS.scale.set(2.5,3.05,1);bangS.visible=false;scene.add(bangS);
const c2id=c=>c==" "?'Space':c==='#'?'Enter':c==='<'?'Backspace':/\d/.test(c)?'Digit'+c:'Key'+c.toUpperCase();
let lastT=performance.now(),heartAt=0,zAt=0,hitAt=0;const tgt=new THREE.Vector3(),tmp=new THREE.Vector3();
function step(now,dt){
const waiting=cc.state==='waiting',cheer=cheering(now);if(cc.state!=='idle'||cheer)cc.lastBusy=now;
const idle=now-Math.max(st.lastKey,st.lastMouse,cc.lastBusy,st.lastPtr),typing=now-st.lastKey<700;
st.rate*=Math.exp(-dt*(now-st.lastKey>600?1.6:0.3));const gT=clamp((st.rate-1.5)/8,0,1);st.gear+=(gT-st.gear)*Math.min(1,dt*(gT>st.gear?2.5:1.0));
const S=1+1.1*st.gear,S2=S*S,fast=now<st.fastUntil||st.gear>0.6&&typing;
st.inten=Math.max(0,st.inten-dt*0.4);const freq=typing||st.inten>0.2?st.tempo:0.6;st.phase+=dt*freq*Math.PI*2;st.ledPh+=dt*(0.8+3.2*st.gear);
st.taps=st.taps.filter(t=>now-t.t0<t.dur);
const mouseOn=st.mode==='kb'&&now-st.lastMouse<1300&&now-st.lastKey>250;
const MX=9.3*MSX;
mo.x*=1-Math.min(1,dt*1.2);mo.z*=1-Math.min(1,dt*1.2);mo.press=Math.max(0,mo.press-dt*8);MS.position.set(MH.x*MSX+mo.x,-0.1*mo.press,MH.z+mo.z);
// 已经站在鼠标旁边时只平滑地跟着鼠标前后挪，不再起跳（起跳那一下手会松开鼠标，就是"脱手抽动"）；从远处过来才横着爬过去
if(mouseOn&&!st.hop&&!st.stomp){const tx=MX,tz=clamp(MS.position.z,-2.4,2.4);if(Math.abs(tx-st.x)>1.2)hopTo(tx,tz,KBY,0.45,clamp(Math.abs(tx-st.x)*28,150,300),0,null,[],now,'scut');
else{st.x+=(tx-st.x)*Math.min(1,dt*6);st.z+=(tz-st.z)*Math.min(1,dt*6)}st.yawT=0.3*MSX}
if(fast&&!st.hop&&st.mode==='kb'&&st.recent.length){let ax=0,az=0;st.recent.forEach(p=>{ax+=p.x;az+=p.z});ax/=st.recent.length;az/=st.recent.length;
st.x+=(clamp(ax,-9.2,9.2)-st.x)*Math.min(1,dt*5*S);st.z+=(clamp(az-LZ,-4.6,3.6)-st.z)*Math.min(1,dt*5*S);st.yawT=Math.sin(st.phase*0.5)*(0.25-0.1*st.gear)}
let crouch=false,air=false,scut=false;
if(st.hop){const H=st.hop,t=now-H.t0;if(t<H.crouch)crouch=true;else{const p=Math.min(1,(t-H.crouch)/H.dur),e=H.type==='scut'?p:ease(p);
scut=H.type==='scut';air=!scut;st.x=H.fx+(H.tx-H.fx)*e;st.z=H.fz+(H.tz-H.fz)*e;st.gy=H.fgy+(H.tgy-H.fgy)*e;st.hy=H.h0*(1-p)+4*H.h*p*(1-p);
if(p>=1){st.hop=null;st.hy=0;air=scut=false;land(H,now)}}}
if(st.stomp&&now-st.stomp.t0>160/S)st.stomp=null;
const back=st.mode==='back',bt=now-st.backAt,sleeping=back&&bt>2300;
// 光标方向（屏幕空间，单位向量；离脑袋近时按比例变小）：眼神、侧身、仰头/低头都用它。打字时不跟光标，盯着键
let gOn=false,gx=0,gy=0;
if(!typing&&!back&&now-st.lastPtr<4000){const W=innerWidth,H=innerHeight;eyeP.set(st.x,st.gy+st.hy+7,st.z+2).project(cam);
const dx=curU*W-(eyeP.x+1)/2*W,dy=curV*H-(1-eyeP.y)/2*H,d=Math.max(Math.hypot(dx,dy),120);gx=dx/d;gy=-dy/d;gOn=true}
if(SLEEP_MS>0&&st.mode==='kb'&&!st.hop&&!st.stomp&&idle>SLEEP_MS)goBack(now);
// 欢呼的原地蹦只在你没在打字、没在用鼠标、也没在踩键时才蹦：身体移动归你的操作优先
if(cheer&&st.mode==='kb'&&now>cc.burstAt){cc.burstAt=now+650;if(!st.hop&&!st.stomp&&!st.taps.length&&!mouseOn&&now-st.lastUserKey>700)hopTo(st.x,st.z,KBY,1.6,300,40,null,[],now,'cheer')}
const wy=st.gy+st.hy;st.vx+=((st.x-st.px)/dt-st.vx)*Math.min(1,dt*20);st.vz+=((st.z-st.pz)/dt-st.vz)*Math.min(1,dt*20);const vy=(wy-st.py)/dt,ay=(vy-st.pvy)/dt;
st.px=st.x;st.pz=st.z;st.py=wy;st.pvy=vy;st.aLV+=clamp(-ay*0.0015,-2,2);st.aRV+=clamp(-ay*0.0015,-2,2);
let sqT=0;if(crouch)sqT=-0.18;else if(air)sqT=clamp(Math.abs(vy)*0.012,0,0.1);else if(back)sqT=-0.04+Math.sin(now*0.0025)*0.025;else sqT=Math.sin(now*0.003)*0.012;
sp('sq',sqT,(crouch?900:280)*S2,(crouch?40:13)*S,dt);
let rollT=0,pitchT=0;
if(st.stomp&&st.stomp.legs.length===1)rollT=-Math.sign(LX[st.stomp.legs[0]])*0.12;else if(air||scut)rollT=clamp(-st.vx*0.01,-0.18,0.18);
else if(st.pet)rollT=Math.sin(now*0.02)*0.12;else if(mouseOn)rollT=-0.08*MSX;else if(cheer)rollT=Math.sin(now*0.016)*0.1;else if(!back)rollT=Math.sin(st.phase*0.5)*(0.06+0.06*st.gear)*(0.4+st.inten);
if(air||scut)pitchT=clamp(st.vz*0.01,-0.15,0.15);else if(sleeping)pitchT=0.1+Math.sin(now*0.002)*0.04;else if(!back)pitchT=0.05*st.gear*Math.sin(st.phase*2)+(gOn&&!st.stomp?-gy*0.17:0);// 光标在上面就往后仰（抬头），在下面就往前探
sp('roll',rollT,170*S2,13*S,dt);sp('pitch',pitchT,150*S2,13*S,dt);
if(!typing&&!mouseOn&&!st.hop&&idle>900){if(now>st.lookAt){st.lookAt=now+1200+Math.random()*2000;const r=Math.random();st.look.set(r<0.4?3:(Math.random()-.5)*36,r<0.4?6:2+Math.random()*6,r<0.4?40:8+Math.random()*10)}
let L=st.look;if(hasPtr&&now-st.lastPtr<2000)L=gaze;st.yawT=back&&bt>1500?0:clamp(Math.atan2(L.x-st.x,L.z-st.z),-0.5,0.5)*0.55}
// 等你批准 / 干完活了：转过来正对用户
// 看光标时侧过身子朝光标那边转（用鼠标时身子要对着鼠标，不转）
if(gOn&&!mouseOn&&!st.hop&&!fast&&st.mode==='kb')st.yawT=clamp(gx*0.55,-0.5,0.5);
const faceUser=(waiting||cheer)&&!typing&&!mouseOn&&st.mode==='kb';if(faceUser&&!st.hop)st.yawT=0;
sp('yaw',st.yawT,90*S2,12*S,dt);
let lookP;if(typing&&st.lastCh&&keys[st.lastCh])lookP=tmp.set(keys[st.lastCh].x,KBY,keys[st.lastCh].z);else if(mouseOn)lookP=MS.position;else if(faceUser)lookP=tmp.set(st.x,7,40);else if(hasPtr&&now-st.lastPtr<2000)lookP=gaze;else lookP=st.look;
crab.updateMatrixWorld(true);const loc=yawG.worldToLocal(tgt.copy(lookP));
let eX=clamp(loc.x*0.03,-0.25,0.25),eY=clamp((loc.y-7)*0.04,-0.6,0.4);
// 眼神跟光标：按光标相对螃蟹脑袋在屏幕上的方向看过去（光标在屏幕任何位置都算）；打字时仍然盯着按下的键
if(gOn){eX=0.25*gx;eY=gy>0?0.4*gy:0.6*gy}
{const tx=gOn?gx:-0.8,ty=gOn?gy:0.6,k=Math.min(1,dt*10);hl.x+=(tx-hl.x)*k;hl.y+=(ty-hl.y)*k}
sp('ex',eX,500,32,dt);sp('ey',eY,500,32,dt);
let aT=0.08+Math.sin(now*0.002)*0.04;if(cheer&&!back)aT=1.15+Math.sin(now*0.018)*0.12;else if(air)aT=0.7*(1-0.3*st.gear);else if(st.stomp)aT=0.35;else if(sleeping)aT=-0.25;else if(typing||st.inten>0.2)aT=0.12+0.1*st.gear;
const pump=air||back||cheer?0:(0.1+0.3*st.gear)*st.inten*Math.sin(st.phase*2);sp('aL',aT+pump,120*S2,10*S,dt);sp('aR',aT-pump,120*S2,10*S,dt);
for(let i=0;i<4;i++){const side=Math.sign(LX[i]);let rt=0,et=1;
if(air){rt=side*0.35;et=0.75}else if(scut){rt=side*0.1+Math.sin(now*0.05*S+i*1.7)*0.4;et=0.94+0.06*Math.sin(now*0.05*S+i)}
else if(st.stomp){rt=side*0.6;et=0.75}else if(back&&!st.hop){rt=side*0.95;et=0.55}else if(crouch){rt=side*0.25;et=0.82}else if(fast){rt=side*(0.15+0.1*st.gear);et=0.92-0.06*st.gear}
spA(st.lr,st.lrV,i,rt,240*S2,15*S,dt);spA(st.le,st.leV,i,et,280*S2,16*S,dt)}
st.mA+=((mouseOn&&!st.hop?1:0)-st.mA)*Math.min(1,dt*9);
if(cheer)st.happyAt=now;
}
const legT=[null,null,null,null],lt=new THREE.Vector3();
function render(now,dt){
const back=st.mode==='back',bt=now-st.backAt,sleeping=back&&bt>2300,yawn=back&&bt>1500&&bt<=2300,g=st.gear;
let groove=0;if(st.mode==='kb'&&!st.hop&&!st.stomp)groove=Math.abs(Math.sin(st.phase))*(0.06+0.15*st.inten+0.6*g*(1-0.5*g));
let spin=0;const s_=(now-st.spinT0)/st.spinDur;if(s_>0&&s_<1)spin=st.spinAmt*eo(s_);
crab.position.set(st.x,st.gy+st.hy+groove,st.z);yawG.rotation.y=st.yaw+spin;tilt.rotation.set(st.pitch,0,st.roll);
const reach=(st.stomp?0.35:0)+(st.taps.length?0.25:0);tilt.position.y=reach+(back&&!st.hop?-0.9:0);
const sy=clamp(1+st.sq,0.8,1.2),sxz=1/Math.sqrt(sy);tilt.scale.set(sxz,sy,sxz);
legT.fill(null);if(st.stomp)st.stomp.legs.forEach((l,j)=>legT[l]={pt:st.stomp.pts[j]||st.stomp.pts[0],lift:0});
st.taps.forEach(t=>{const p=(now-t.t0)/t.dur,lh=0.9*(1-0.4*g);legT[t.leg]={pt:t.pt,lift:p<0.35?(p/0.35)*lh:Math.max(0,1-(p-0.35)/0.25)*lh}});
crab.updateMatrixWorld(true);
legs.forEach((gl,i)=>{const T=legT[i];if(!T||spin){gl.rotation.set(0,0,st.lr[i]);gl.scale.y=st.le[i];return}
const l=body.worldToLocal(lt.copy(T.pt));l.y+=T.lift;const dx=l.x-LX[i],dz=l.z-LZ,dy=HIPY-l.y,L=Math.max(0.6,Math.hypot(dx,dy,dz));
gl.rotation.set(-Math.asin(clamp(dz/L,-0.85,0.85)),0,Math.asin(clamp(dx/L,-0.85,0.85)));gl.scale.y=clamp(L/2,0.6,1.9)});
// 手臂分配：mArm = 用鼠标的那只（右手模式是右臂），oArm = 另一只。
// 顺序：先摆状态手势，最后按 st.mA（0..1，"手在鼠标上"的程度）把 mArm 连续地混到够鼠标的姿势。
// 这样状态手势和用鼠标同时发生时，握鼠标的手不会在两种姿势之间硬切（以前的"抽动"），状态手势改由空着的手做。
const mArm=MSX>0?arms[1]:arms[0],oArm=MSX>0?arms[0]:arms[1];// 掉头后螃蟹右手 = arms[0]（世界 -x）
let mRaise=MSX>0?st.aR:st.aL,mN=2,mAz=0,oRaise=MSX>0?st.aL:st.aR,oN=2;
const ce=now-cc.cheerT0,cheerOn=ce<CHEER_MS&&st.mode==='kb';
// 干完活了（优先于挥手）：双臂一格一格长到 6 格，高举过头顶；结束前再一格一格缩回去。在用鼠标时只有空着的手举
if(cheerOn){const nC=clamp(2+Math.floor(Math.min(ce,CHEER_MS-ce)/50),2,6);mN=oN=nC}
// 等你批准：右钳按像素台阶一格一格地挥；你在打字时先不挥（只留头顶"!"）。右手在用鼠标时，改由左钳挥，按 mA 平滑交接
const waveOn=!cheerOn&&cc.state==='waiting'&&st.mode==='kb'&&!st.hop&&now-st.lastUserKey>700;
if(waveOn){const w=Math.round(Math.sin(now*0.0095)*2)/2,raise=1.25+w*0.3;
if(MSX>0){mRaise=raise;mN=5;oRaise+=(raise-oRaise)*st.mA;oN=2+3*st.mA}else{oRaise=raise;oN=5}}
if(st.mA>0.01){tgt.set(MS.position.x,1.6,MS.position.z+0.5);body.worldToLocal(tgt);
const dx=tgt.x-6*MSX,dy=tgt.y-5,dz=tgt.z,hz=Math.hypot(dx,dz),L=Math.hypot(hz,dy),ang=Math.atan2(dy,hz),az=MSX>0?-Math.atan2(dz,dx):Math.atan2(dz,-dx);
mRaise+=(ang-mRaise)*st.mA;mN+=(clamp(L,2,9)-mN)*st.mA;mAz=az*st.mA}
setArm(mArm,mRaise,mN,mAz);setArm(oArm,oRaise,oN,0);
const blink=now>st.blinkAt&&now<st.blinkAt+120;if(now>st.blinkAt+120)st.blinkAt=now+2500+Math.random()*3000;
const happy=st.pet||now-st.happyAt<700;
const open=sleeping?0.12:yawn?clamp(1-(bt-1500)/800,0.12,1):blink?0.12:happy?0.3:(g>0.85?0.75:1);
eyes.forEach(E=>{E.e.scale.y+=(open-E.e.scale.y)*Math.min(1,dt*(blink?40:14));E.e.position.x=E.x+Math.round(st.ex/0.25)*0.25;E.e.position.y=7-(1-E.e.scale.y)*0.8+Math.round(st.ey/0.25)*0.125;
E.h.visible=E.e.scale.y>0.6;const hy=Math.max(0,E.e.scale.y-0.25);// 眼珠半高减去高光半边
E.h.position.x=E.e.position.x+Math.round(hl.x)*0.25;E.h.position.y=E.e.position.y+Math.round(hl.y*hy/0.25)*0.25});
blush.visible=happy;
if(st.mode==='kb'&&(st.inten>0.35||g>0.2)&&now>st.noteAt){st.noteAt=now+(520+Math.random()*300)/(1+1.5*g);sprite(P.note,st.x+(Math.random()<.5?-1:1)*(4+Math.random()*3),st.gy+11,st.z,1.3,1.5,1100,3.2+2*g,(Math.random()-.5)*2,false,PAL[Math.floor(Math.random()*5)])}
if(st.mode==='kb'&&g>0.75&&now>st.sweatAt){st.sweatAt=now+900;sprite(P.sweat,st.x+(Math.random()<.5?-6.2:6.2),st.gy+10,st.z+1,0.9,1.1,700,-1.5,1.2)}
}
// 灯带：跑马灯、打字时按挡位亮起的电平条、踩键处的闪光、大写锁定染绿和切换时的扫光。拆掉以后（自用版有额度显示块）什么都不算
const ledCol=new THREE.Color();
function ledTick(now){if(!led)return;const col=ledCol;const chase=(st.ledPh*3)%LEDN,half=(LEDN-1)/2,vu=st.gear*(0.92+0.08*Math.abs(Math.sin(st.phase*2)));
for(let i=0;i<LEDN;i++){const cd=Math.abs(i-half)/half;if(cd<=vu&&st.gear>0.04){col.copy(C(cd<0.5?0x3ddc97:cd<0.8?0xffc93c:0xff5e5b)).multiplyScalar(1.1);led.setColorAt(i,col);continue}
let d=Math.abs(i-chase);d=Math.min(d,LEDN-d);const fl=st.flash*Math.max(0,1-Math.abs(-13.5+i-st.flashX)/4);
const lv=0.25+Math.max(0,1-d/3)*(0.25+0.75*st.inten)+fl;col.copy(C(PAL[(i>>1)%5])).multiplyScalar(clamp(lv,0,1.2));if(capsOn)col.lerp(CAPSC,0.4);led.setColorAt(i,col)}
// 大写锁定切换：一道光从左扫到右（打开是绿光，关上是白光）
{const sw=(now-capsT0)/450;if(sw<1.25)for(let i=0;i<LEDN;i++){const dd=Math.abs(i-sw*LEDN);if(dd<3){col.copy(capsOn?CAPSC:C(0xffffff)).multiplyScalar(1.25-dd*0.3);led.setColorAt(i,col)}}}
led.instanceColor.needsUpdate=true;
}
function fxUpdate(now,dt){ringTick(now);st.flash=Math.max(0,st.flash-dt*3);
for(const ch in keys){const k=keys[ch];k.glow=Math.max(0,k.glow-dt*2.4);const lock=ch==='CapsLock'&&capsOn;if(lock)k.glow=Math.max(k.glow,0.62+0.08*Math.sin(now*0.005));const gc=lock?CAPSC:k.gc;
k.mat.color.copy(k.base).lerp(gc,Math.min(1,k.glow*1.3));k.mat.emissive.copy(gc).multiplyScalar(k.glow*0.45);k.g.position.y=1.1-0.32*clamp((k.glow-0.45)*2.2,0,1)}
mBtn.forEach(B=>{B.glow=Math.max(0,B.glow-dt*3);B.mat.color.copy(B.base).lerp(B.gc,Math.min(1,B.glow*1.3));B.mat.emissive.copy(B.gc).multiplyScalar(B.glow*0.45)});
mLed.material.color.copy(C(PAL[Math.floor(now/700)%5]));
ledTick(now);
dust.forEach(d=>{if(!d.m.visible)return;d.t+=dt;if(d.t>d.life){d.m.visible=false;return}d.vy-=22*dt;d.m.position.x+=d.vx*dt;d.m.position.y=Math.max(0.17,d.m.position.y+d.vy*dt);d.m.position.z+=d.vz*dt;d.m.scale.setScalar(1-d.t/d.life)});
confetti.forEach(d=>{if(!d.m.visible)return;d.t+=dt;if(d.t>d.life){d.m.visible=false;return}d.vy-=16*dt;d.vx*=1-Math.min(1,dt*1.5);d.m.position.x+=d.vx*dt;d.m.position.z+=d.vz*dt;
const y=d.m.position.y+d.vy*dt;if(y<0.1){d.m.position.y=0.1;d.vy=0;d.vx=0;d.vz=0}else{d.m.position.y=y;d.m.rotation.x+=d.spin*dt;d.m.rotation.y+=d.spin*0.7*dt}
const f=d.t/d.life;d.m.scale.setScalar(f<0.75?1:1-(f-0.75)/0.25)});
for(let i=fx.length-1;i>=0;i--){const q=fx[i],p=(now-q.t0)/q.life;if(p>=1){scene.remove(q.o);q.o.material.dispose();if(q.kind==='ring')q.o.geometry.dispose();fx.splice(i,1);continue}
if(q.kind==='ring'){const s=(1+3.2*eo(p))*q.size;q.o.scale.set(s,s,s);q.o.material.opacity=0.9*(1-p)}
else{const t=p*q.life/1000;q.o.position.y=q.y0+q.vy*t-1.6*t*t;q.o.position.x=q.x0+q.vx*t;q.o.material.opacity=(p<.55?1:1-(p-.55)/.45)*q.op;q.o.material.rotation=Math.round(q.rot*Math.sin(p*6)*8)/8;
if(q.pop){const k=p<0.12?0.5+p/0.12*0.75:1.25-Math.min(1,(p-0.12)/0.18)*0.25;q.o.scale.set(q.sx*k,q.sy*k,1)}}}
if(st.pet&&now>heartAt){heartAt=now+260;sprite(P.heart,st.x+(Math.random()-.5)*5,st.gy+12,st.z,1.5,1.3,1000,4,(Math.random()-.5)*2)}
if(st.mode==='back'&&now-st.backAt>2300&&now>zAt){zAt=now+850;sprite(P.z,st.x+4,st.gy+10,st.z,1.3,1.3,1700,3,1.2)}
// 干完活了：星星 + 彩色碎屑
if(cheering(now)&&st.mode==='kb'){if(now>cc.sparkAt){cc.sparkAt=now+170;sprite(P.spark,st.x+(Math.random()-.5)*14,st.gy+7+Math.random()*6,st.z,1.4,1.4,650,2.5,(Math.random()-.5)*3)}
if(!cc.confettiDone){cc.confettiDone=true;confettiBurst(st.x,st.gy+11,st.z,36)}}else if(!cheering(now))cc.confettiDone=false}
// 省电：画一帧的开销基本固定（和在干什么无关），所以按"现在有没有动静"决定帧率。
// 0 = 有动静（打字、干活、跳、踩键、摸、欢呼、光标/鼠标刚动过……）按上限画；1 = 醒着没动静（呼吸、眨眼、东张西望）30 帧；2 = 睡着 20 帧。
function calm(now){if(cc.state==='working'||cheering(now)||love.on||st.pet||st.hop||st.stomp||st.taps.length||st.mode==='jump'||st.gear>0.05)return 0;
if(now-Math.max(st.lastKey,st.lastMouse,st.lastPtr,st.happyAt,capsT0,st.spinT0+st.spinDur)<1500)return 0;
return st.mode==='back'&&now-st.backAt>2300?2:1}
function frameGap(now){let f=LITE?30:FPS>0?FPS:1000;const c=Math.max(calm(now),GHOST?1:0);
if(LITE||MOTION==='balanced'){if(c===2)f=Math.min(f,20);else if(c===1)f=Math.min(f,30)}/* 淡成幽灵时几乎看不见，最多 30 帧 */
else if(MOTION==='saver')f=Math.min(f,c===2?20:30);
else if(c===2)f=Math.min(f,30);// 流畅：只有睡着时降到 30 帧
return f>=1000?0:1000/f}
// 门槛按实际的动画帧间隔放宽半个间隔：显卡被游戏占满时浏览器给的动画帧会变稀、变不均匀（实测 120Hz 屏只给约 50 次/秒），
// 以前"离上一帧不到 间隔-3ms 就跳过"会再扔掉一半，60 帧档实际只剩 24～29 帧；现在帧给得稀就每次都画
function loop(now){const ri=now-lastRaf;lastRaf=now;if(ri>0&&ri<100)rafAvg+=(ri-rafAvg)*0.1;const gap=frameGap(now);
if(now-lastFrame<gap-Math.min(gap*0.5,rafAvg*0.5)){requestAnimationFrame(loop);return}lastFrame=now;const dt=Math.min(0.05,Math.max(0.001,(now-lastT)/1000));loveTick(now);
// Claude Code 在干活：埋头狂敲，速度忽快忽慢；用户自己在打字或用鼠标时让给用户
if(cc.state==='working'&&!cheering(now)&&now>cc.workNext){if(now-st.lastUserKey>1500&&now-st.lastMouse>1300&&st.mode!=='jump'){const L='ASDFGHJKLQWERTYUIOPZXCVBNM   #<1290';press(c2id(L[Math.floor(Math.random()*L.length)]),now,false)}
const wave=0.5+0.5*Math.sin((now-cc.workT0)/2600-Math.PI/2);cc.workNext=now+60+360*(1-wave)+Math.random()*40}
const waiting=cc.state==='waiting';
badgeTick(now,cc.state==='working'&&!waiting&&!cheering(now))/* 一次只显示一个状态：欢呼时先收起星芒和小标，欢呼完还在干活再亮 */;if(spinS.visible)spinS.material.map=SPIN[SEQ[Math.floor(now/130)%SEQ.length]]/* 头顶星号固定 130ms 一帧，不跟挡位加速 */;
bangS.visible=waiting;if(waiting)bangS.position.set(st.x+1.5*MSX,st.gy+st.hy+14.6+(Math.floor(now/320)%2)*0.35,st.z);
const n=Math.max(1,Math.ceil(dt/0.008)),h=dt/n;for(let i=0;i<n;i++)step(lastT+(i+1)*h*1000,h);lastT=now;cabTick(dt);
render(now,dt);fxUpdate(now,dt);
if(now>hitAt){hitAt=now+50;crab.updateMatrixWorld(true);hitTest()}
R.render(scene,cam);requestAnimationFrame(loop)}
// 测试用：不等动画帧，直接把模拟往前推 ms 毫秒（页面被隐藏时 requestAnimationFrame 会被节流）
window.__pet.advance=ms=>{let t=lastT;const end=t+ms;while(t<end){t+=16;window.__fakeT=t;loveTick(t);for(let i=1;i<=2;i++)step(lastT+i*8,0.008);cabTick(0.016);render(t,0.016);fxUpdate(t,0.016);lastT=t}};
requestAnimationFrame(t=>{lastT=t;requestAnimationFrame(loop)});
send({t:'ready'});measure();
})();
