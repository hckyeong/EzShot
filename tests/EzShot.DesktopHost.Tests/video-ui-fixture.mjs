import { mountVideoEditor } from "../../src/EzShot.Desktop/src/video-editor.js";

const root=document.querySelector("#app");
const placement={id:"p",x:0,y:0,width:160,height:90,preserveAspect:true,stretch:true};
const style={opacity:1,strokeColor:"#FFFF453A",strokeWidth:4};
const makeAsset=(id,name)=>({id,name,width:160,height:90,duration:6,available:true,managed:false,hasAudio:id==="a",
  createdAt:"2026-12-01T00:00:00Z",frameRateNumerator:30,frameRateDenominator:1});
const makeClip=(id,assetId,trackId,placementId)=>({id,assetId,trackId,placementId,start:0,end:5,sourceIn:0,sourceOut:5,speed:1,playbackSpeed:1});
const state={projectId:"test",revision:0,canUndo:true,canRedo:false,sourceMode:false,sourceAsset:null,position:0,duration:5,displayDuration:5,
  canvas:{x:0,y:0,width:160,height:90},settings:{width:160,height:90,frameRateNumerator:30,frameRateDenominator:1,playbackSpeed:1},
  pixelsPerSecond:120,view:{zoom:1,offsetX:0,offsetY:0},backgroundColor:"#FF000000",divisor:2,fps:0,ramPercent:20,
  selection:{clipIds:[],effectIds:[],primary:null},assets:[makeAsset("a","첫 영상"),makeAsset("b","가운데 영상"),makeAsset("c","끝 영상")],
  clips:[makeClip("ca","a","va","p"),makeClip("cb","b","vb","q")],placements:[{...placement,x:64,width:96},{...placement,id:"q",width:58,height:40}],
  tracks:[{id:"va",name:"영상 1",isMuted:false},{id:"vb",name:"영상 2",isMuted:false}],effectTracks:[{id:"e",name:"텍스트",isVisible:true}],
  layerOrder:["va","vb","e"],effects:[{...placement,id:"text",trackId:"e",kind:"Text",start:3,end:4,isVisible:true,style:{...style,text:"원고"}}],
  activeClips:["ca","cb"],activeEffects:[],snap:true,timelineHeight:252};

window.calls=[];
window.updateFrame=()=>Array.from(document.querySelectorAll(".v-viewport canvas")).map(item=>[item.width,item.height,item.hidden]);

// 사진 없는 테스트 상태에서도 실제 프레임 표현에 알려진 원시 BGRA 값을 공급합니다.
function frame(at) {
  const w=80,h=46, buffer=new ArrayBuffer(24+w*h*4),header=new DataView(buffer), pixels=new Uint8Array(buffer,24);
  for (const [offset,value] of [[0,w],[4,h],[8,w*4],[12,w*h*4]]) header.setInt32(offset,value,true);
  header.setBigInt64(16,BigInt(Math.round(at*10_000_000)),true);
  for (let i=0;i<pixels.length;i+=4) {pixels[i]=16; pixels[i+1]=32; pixels[i+2]=224; pixels[i+3]=255;}
  return buffer;
}

// 실제 화면 호출을 추적하며 파일 쓰기 없이 기존 편집 상태와 같은 응답을 줍니다.
const api={
  async call(method,args={}) {
    window.calls.push([method,args]);
    if (method==="video.projects") return {projects:[]};
    if (method==="video.fonts") return ["Arial"];
    if (method==="video.cache") return {revision:4,ranges:[{start:0,end:2}],bytes:128000};
    if (method==="video.waveform") return {bins:[{minimum:-.2,maximum:.4,rms:.3}],failed:false};
    if (method==="video.export") return {path:args.path};
    if (method==="video.interaction") return null;
    if (method==="video.source") {state.sourceMode=true;state.sourceAsset=args.assetId;}
    if (method==="video.program") state.sourceMode=false;
    if (method==="video.command") {
      if (args.operation==="clearSelection") state.selection={clipIds:[],effectIds:[],primary:null};
      if (args.operation==="select") state.selection={clipIds:args.effect?[]:[args.id],effectIds:args.effect?[args.id]:[],primary:{id:args.id,isEffect:!!args.effect}};
      if (args.operation==="view") state.view={zoom:args.zoom,offsetX:args.offsetX,offsetY:args.offsetY};
      if (args.operation==="selectPlacements") {
        const clipIds=[...new Set([...(args.additive?state.selection.clipIds:[]),...(args.ids??[])])];
        state.selection={...state.selection,clipIds};
      }
      if (args.operation==="seek") state.position=args.at;
      if (args.operation==="speed") { state.revision++; state.clips.filter(clip=>state.selection.clipIds.includes(clip.id)).forEach(clip=>clip.playbackSpeed=args.value); }
      if (args.operation==="addEffect") {
        state.revision++;
        state.effects.push({id:"shape",trackId:"e",kind:args.kind,start:state.position,end:5,x:args.x,y:args.y,width:args.width,height:args.height,style:args.style,isVisible:true});
      }
    }
    return structuredClone(state);
  },
  async bytes(method,args={}) {
    window.calls.push([method,args]);
    if (method==="video.frame"||method==="video.trimFrame") return frame(args.at??args.sourceTime??0);
    if (method==="video.draftTiles") {
      const meta=new TextEncoder().encode(JSON.stringify({canvasBounds:state.canvas,scaleX:.5,scaleY:.5,removed:[],tiles:[{x:0,y:0,width:2,height:2}],
        draft:{placements:[],effect:{...placement,trackId:"e",kind:args.shape??"Rectangle",start:0,end:5,id:"draft",style,isVisible:true}}}));
      const bytes=new Uint8Array(4+meta.length+16);
      new DataView(bytes.buffer).setUint32(0,meta.length,true);bytes.set(meta,4);bytes.fill(255,4+meta.length);return bytes.buffer;
    }
    return new ArrayBuffer(0);
  },
  async openFiles(){return[];},
  async saveFile(){return "E:/검사.mp4";},
  async pickFolder(){return null;},
  async onFileDrop(){return ()=>{};},
  async openEditor(){},
  async closeEditor(){window.calls.push(["window.close",{}]);},
};
try {
  window.closeVideo=await mountVideoEditor(root,{api,initial:{},async onOpen(){return ()=>{};}});
  document.body.dataset.ready="yes";
} catch(error) {document.body.dataset.error=String(error);}
