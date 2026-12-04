import { VideoDraftSurface } from "../../src/EzShot.Desktop/src/video-inspection";
const results=[];
// 실제 캔버스에 불투명·반투명·투명 타일을 전달해 버퍼 재사용과 색 변환을 검사합니다.
function check(condition,message) { if (!condition) throw new Error(message); }
// 네이티브와 같은 타일 메시지를 최소 크기로 생성합니다.
function packet(removed=false) {
  const meta={canvasBounds:{x:0,y:0,width:2,height:2},scaleX:1,scaleY:1,tiles:removed?[]:[{x:0,y:0,width:2,height:2}],removed:removed?[{x:0,y:0}]:[],draft:{placements:[]}};
  const json=new TextEncoder().encode(JSON.stringify(meta));
  const bytes=new Uint8Array(4+json.length+(removed?0:16));
  new DataView(bytes.buffer).setUint32(0,json.length,true); bytes.set(json,4);
  if(!removed) bytes.set([10,20,30,255, 32,64,96,128, 90,80,70,0, 255,255,255,255],4+json.length);
  return bytes.buffer;
}
try {
  const host=document.createElement("div"); document.body.append(host);
  const surface=new VideoDraftSurface(host),stage={left:0,top:0,scale:1},basis={x:0,y:0,width:2,height:2};
  surface.update(packet(),stage,basis);
  const first=surface.tiles.get("0,0"),canvas=host.firstChild;
  check(JSON.stringify([...first.image.data])===JSON.stringify([30,20,10,255,191,128,64,128,0,0,0,0,255,255,255,255]),"알파 또는 색상 변환 불일치");
  const resets=[]; const observer=new MutationObserver(records=>resets.push(...records)); observer.observe(canvas,{attributes:true,attributeFilter:["width","height"]});
  surface.update(packet(),stage,basis);
  check(surface.tiles.get("0,0").image===first.image&&host.firstChild===canvas,"동일 크기 버퍼 재생성");
  check(observer.takeRecords().length===0,"캔버스 크기 재설정"); observer.disconnect();
  surface.update(packet(true),stage,basis); check(host.childElementCount===0,"삭제 타일 잔존");
  surface.update(packet(),stage,basis); surface.clear(); check(host.hidden&&host.childElementCount===0&&surface.tiles.size===0,"종료 시 버퍼 잔존");
  results.push({name:"타일 버퍼 재사용·알파 색상·삭제·조작 종료 해제",passed:true});
} catch(error) { results.push({name:"조작 타일",passed:false,error:String(error)}); }
const result=document.createElement("pre");result.id="results";result.textContent=JSON.stringify(results);document.body.append(result);
