using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace PicoArena
{
    // A spatial match programme: the assembly board, live score bug and final ticket share
    // the same two lane labels, seat numbers and team colours. None is a source of game state.
    public sealed partial class ArenaPractice
    {
        private readonly List<Material> crewMats = new List<Material>();

        private readonly TextMesh[] crewNames=new TextMesh[6],crewPresence=new TextMesh[6];
        private TextMesh crewCountBlue,crewCountRed;
        private Transform crewLive,crewReceipt;
        private TextMesh liveClock,liveCall,liveSelf,receiptScore,receiptTag,receiptDetail;
        private bool crewHeld,receiptRoster;

        private float crewPaintAt;
        private SpatialButton crewChooseBlue, crewChooseRed;
        private void DisposeCrew(){foreach(var m in crewMats)if(m)Destroy(m);crewMats.Clear();}
        private Transform CrewRoot(string n,Transform parent){
            var t=new GameObject(n).transform;t.SetParent(parent,false);return t;
        }
        private TextMesh Type(Transform p,string s,float x,float y,float z,float size,Color c,bool left=false){
            var t=CreateWorldLabel(p,s,new Vector3(x,y,z),size,c);t.richText=false;
            if(left){t.anchor=TextAnchor.MiddleLeft;t.alignment=TextAlignment.Left;}
            t.lineSpacing=.84f;return t;
        }
        // PHASEBREAK: permanent side identity (wing vs broken ring), not just colour.
        private static readonly Color32 Night=new Color32(8,12,24,255), N2=new Color32(22,30,49,255),
            Wave=new Color32(51,223,253,255), Violet=new Color32(91,86,255,255), BDeep=new Color32(24,41,111,255),
            Ember=new Color32(255,99,65,255), Pink=new Color32(255,49,118,255), RDeep=new Color32(109,25,59,255),
            Lime=new Color32(216,255,91,255), Chalk=new Color32(244,249,255,255), Grey=new Color32(142,161,184,255);
        private Material phaseInk;
        private TextMesh phaseBlueScore,phaseRedScore,phaseSeat;
        private Transform phaseEvent,phaseResultIntro;
        private float phaseEventAt=-10f,phaseFinalAt=-10f;
        private int phaseEventSerial=-1;
        private PhaseSheet Sheet(Transform p,string n)=>CrewRoot(n,p).gameObject.AddComponent<PhaseSheet>();
        private void Seal(PhaseSheet s){
            if(!phaseInk){var shader=Resources.Load<Shader>("PhaseInk");phaseInk=new Material(shader);crewMats.Add(phaseInk);}
            s.Seal(phaseInk);
        }
        private TextMesh PhaseType(Transform p,string str,float x,float y,float z,float size,Color ink,bool left=false,bool italic=false){
            var t=Type(p,str,x,y,z,size,ink,left);
            if(italic)t.fontStyle=FontStyle.BoldAndItalic;
            return t;
        }
        private static Color32 SideHi(int i)=>i==0?Wave:Ember;
        private static Color32 SideLo(int i)=>i==0?Violet:Pink;
        private static Color32 SideDeep(int i)=>i==0?BDeep:RDeep;
        private static string SideCode(int i)=>i==0?"VECTOR":"RIFT";
        private static string SideName(int i)=>i==0?"蓝队 · 折翼":"红队 · 裂环";
        private SpatialButton PhaseButton(Transform p,string label,float x,float y,float w,int side,Action click){
            return CreateLaneButton(p, label, new Vector3(x, y, 2.42f), w, .21f, .107f,
                side < 0 ? Grey : SideHi(side), side < 0 ? N2 : SideDeep(side), click);
        }

        private SpatialButton CreateLaneButton(Transform parent, string label, Vector3 position,
            float width, float height, float fontSize, Color32 accent, Color32 fill, Action click)
        {
            var body = CrewRoot("Btn_" + label, parent);
            body.localPosition = position;
            var plate = Sheet(body, "Lane vectors");
            float slant = Mathf.Min(height * .31f, width * .12f);
            float faceWidth = width - slant;
            // Compress the idle gradient around its midpoint; focus still uses the full team accent.
            Color32 faceLeft = Color32.Lerp(N2, fill, .10f);
            Color32 faceRight = Color32.Lerp(fill, N2, .10f);
            Color32 idleAccent = Color32.Lerp(accent, fill, .20f);
            plate.Strip(0, 0, faceWidth, height, slant, 0, faceLeft, faceRight);
            plate.Strip(-faceWidth * .44f, 0, height * .10f, height * .86f, slant * .86f, -.012f, idleAccent, idleAccent);
            plate.Line(-width * .47f, -height * .5f, faceWidth * .47f, -height * .5f,
                height * .035f, -.014f, idleAccent, faceRight);
            Seal(plate);

            var focus = Sheet(body, "Focus line");
            focus.Line(-width * .47f, -height * .5f, faceWidth * .47f, -height * .5f,
                height * .065f, -.019f, Chalk, accent);
            Seal(focus);
            focus.gameObject.SetActive(false);
            var text = PhaseType(body, label, 0, 0, -.04f, fontSize, Chalk);
            return new SpatialButton(body, new Vector2(width, height), accent, text, click, focus.gameObject);
        }

        private void BuildCrewBoard(Transform p){
            var g=Sheet(p,"Team intro broadcast plates");
            g.Strip(0,1.76f,3.52f,1.61f,.09f,2.70f,Night,N2);
            g.Strip(0,2.58f,3.43f,.022f,.015f,2.66f,Wave,Pink);
            PhaseType(p,"PICO  /  ARENA", -1.57f,2.465f,2.60f,.081f,Chalk,true,true);
            roomWaitHeader=PhaseType(p,"",0,2.465f,2.60f,.095f,Chalk,false,true);
            PhaseType(p,"PHASEBREAK  :  3V3",1.12f,2.465f,2.60f,.066f,Lime);
            for(int s=0;s<2;s++){
                float x=s==0?-.89f:.89f, sign=s==0?1:-1;
                Color32 hi=SideHi(s),lo=SideLo(s),deep=SideDeep(s);
                g.Strip(x,2.095f,1.57f,.54f,sign*.15f,2.66f,s==0?deep:Night,s==0?Night:deep);
                g.Strip(x,2.34f,1.50f,.012f,0,2.64f,hi,deep);
                g.Crest(s,x-.44f,2.103f,.47f,2.625f,hi,lo);
                g.Strip(x+.54f,2.14f,.036f,.34f,sign*.14f,2.64f,deep,lo);
                g.Strip(x+.60f,2.14f,.011f,.34f,sign*.14f,2.64f,lo,hi);
                PhaseType(p,SideCode(s),x+.05f,2.133f,2.60f,.187f,Chalk,false,true);
                PhaseType(p,SideName(s),x+.04f,1.986f,2.60f,.083f,hi);
                for(int k=0;k<3;k++){
                    int i=k+s*3;float y=1.745f-k*.192f;
                    g.Strip(x,y,1.50f,.162f,.04f,2.66f,N2,Night);
                    g.Strip(x-.671f,y,.112f,.162f,.038f,2.64f,deep,lo);
                    PhaseType(p,(k+1).ToString(),x-.666f,y,2.60f,.073f,Chalk);
                    crewNames[i]=PhaseType(p,"",x-.535f,y,2.60f,.117f,Chalk,true);
                    crewPresence[i]=PhaseType(p,"",x+.46f,y,2.60f,.077f,hi);
                }
                var count=PhaseType(p,"",x,1.165f,2.60f,.070f,hi,false,true);
                if(s==0)crewCountBlue=count;else crewCountRed=count;
            }
            g.Strip(0,2.10f,.38f,.275f,.075f,2.60f,Night,N2);PhaseType(p,"VS",0,2.10f,2.55f,.156f,Lime,false,true);
            g.Line(-.02f,1.83f,-.02f,1.26f,.008f,2.64f,Wave,Pink);
            Seal(g);
            roomWaitRules=PhaseType(p,"",0,1.004f,2.60f,.057f,Grey);
            crewChooseBlue=PhaseButton(p,"加入蓝队",-1.02f,.76f,.73f,0,()=>ChooseCrew(0));spatialButtons.Add(crewChooseBlue);
            crewChooseRed=PhaseButton(p,"加入红队",0,.76f,.73f,1,()=>ChooseCrew(1));spatialButtons.Add(crewChooseRed);
            spatialButtons.Add(PhaseButton(p,"离开房间",1.02f,.76f,.73f,-1,LeaveOnlineRoomToBrowse));
        }

        private void ChooseCrew(int team){
            var r=lanSync?.CurrentRoom;if(r==null || r.state!="WAITING")return;
            if(lanSync.LocalTeam==team){ShowCallout("你已在这支队伍",PracticeStage.Cyan,1f);return;}
            if(CountTeam(r,team)>=3){ShowCallout("该队三个席位已满",PracticeStage.Amber,1.3f);return;}
            lanSync.SwitchTeam(team); // The rendered seat changes only after the server snapshot.
        }
        internal static int CountTeam(RoomStateDto r,int t){
            int n=0;if(r?.players!=null)foreach(var p in r.players)if(p!=null&&p.team==t)n++;return n;
        }
        internal static RoomPlayerDto CrewSeat(RoomStateDto r,int n){
            if(n<0 || n>=6)return null;
            if(r?.players!=null)foreach(var p in r.players)if(p!=null&&p.slot==n&&p.team==n/3)return p;return null;
        }
        internal static string CrewName(string raw){
            if(string.IsNullOrWhiteSpace(raw))return "队员";
            raw=raw.Trim().Replace('\n',' ').Replace('\r',' ').Replace('\t',' ');
            var e=System.Globalization.StringInfo.GetTextElementEnumerator(raw);var sb=new System.Text.StringBuilder();int n=0;
            while(e.MoveNext()){if(n++==7){sb.Append("…");break;}sb.Append(e.GetTextElement());}return sb.ToString();
        }
        private void RefreshCrewBoard(RoomStateDto r,string anchor){
            roomWaitHeader.text="对阵席    /    "+r.code;
            crewCountBlue.text="BLUE   //   "+CountTeam(r,0)+" / 3  入席";
            crewCountRed.text="RED   //   "+CountTeam(r,1)+" / 3  入席";
            crewChooseBlue.Label.text = lanSync.LocalTeam==0 ? "你在蓝队" : CountTeam(r,0)>=3 ? "蓝队已满" : "加入蓝队";
            crewChooseRed.Label.text = lanSync.LocalTeam==1 ? "你在红队" : CountTeam(r,1)>=3 ? "红队已满" : "加入红队";
            for(int i=0;i<6;i++){
                var p=CrewSeat(r,i);
                crewNames[i].text=p==null?"空席":CrewName(p.name);
                crewPresence[i].text=p==null?"—":(!p.online?"离线":!p.located?"待定位":p.isBot?"训练机":p.id==lanSync.LocalId?"我 · 到场":"已到场");
            }
            var rules=r.rules??new RoomRulesDto();
            roomWaitRules.text=$"目标 {rules.winKo}  /  {rules.duration}s  /  开赛由裁判确认\n{anchor}";
            roomWaitRules.color=Grey;
        }
        private Transform phaseStadium,phasePoint;
        private TextMesh pointText;
        private int lastBlue=-1,lastRed=-1,phaseHudTeam=-1;
        private float pointUntil;
        private void BuildDesktopStadium(){
            // Camera-facing end-wall graphics are desktop-only. MR keeps the real room, its
            // sightlines and all original safety lines. These meshes have no colliders.
            phaseStadium=CrewRoot("Private match / arena endlines",stage.Root);
            for(int t=0;t<2;t++){
                var wall=CrewRoot(t==0?"Home / Vector":"Away / Rift",phaseStadium);
                wall.localPosition=new Vector3(0,0,t==0?PracticeStage.CourtMinZ-.43f:PracticeStage.CourtMaxZ+.27f);
                wall.localRotation=Quaternion.Euler(0,t==0?180:0,0);
                var g=Sheet(wall,"Fixed venue ribbons");
                Color32 hi=SideHi(t),lo=SideLo(t),deep=SideDeep(t);
                // Keep the centre behind the players quiet; a faint open banner, not another floaty HUD.
                g.Strip(0,2.0f,7.35f,2.45f,.03f,0,Night,N2);
                for(int s=-1;s<=1;s+=2){
                    g.Strip(2.62f*s,2.0f,1.84f,2.43f,s*.56f,-.02f,Night,deep);
                    for(int k=0;k<5;k++)g.Strip((2.0f+k*.18f)*s,2.0f,.036f,2.34f,s*.56f,-.032f,N2,deep);
                    g.Crest(t,2.65f*s,2.09f,.98f,-.045f,deep,lo);
                    g.Line(1.80f*s,1.45f,3.31f*s,1.45f,.016f,-.05f,hi,deep);
                }
                for(int a=0;a<15;a++){
                    float x=-3.4f+a*.48f;g.Strip(x,3.24f,.37f,.022f,.015f,-.015f,a%3==0?hi:deep,deep);
                }
                g.Line(-3.52f,.78f,3.52f,.78f,.02f,-.03f,deep,hi);
                Seal(g);
                PhaseType(wall,"P H A S E B R E A K",0,2.94f,-.07f,.127f,Grey,false,true);
                PhaseType(wall,SideCode(t)+"    /    "+(t==0?"01":"02"),0,2.73f,-.07f,.078f,hi,false,true);
            }
        }

        private void BuildCrewLive(){
            crewLive=CrewRoot("PHASEBREAK / arena broadcast",stage.Root);
            var tab=Sheet(crewLive,"Floating match bug");
            // Wide, shallow, mirrored, no centre-of-play overlay; 2.5 m from the head.
            tab.Strip(0,.76f,1.98f,.19f,.05f,2.50f,Night,N2);
            for(int t=0;t<2;t++){
                float sign=t==0?-1:1;
                tab.Strip(.71f*sign,.76f,.56f,.19f,-sign*.09f,2.47f,t==0?BDeep:RDeep,Night);
                tab.Crest(t,.88f*sign,.76f,.15f,2.44f,SideHi(t),SideLo(t));
                tab.Line(.98f*sign,.65f,.30f*sign,.65f,.015f,2.44f,SideHi(t),SideLo(t));
                PhaseType(crewLive,SideCode(t),.65f*sign,.76f,2.42f,.076f,Chalk,false,true);
            }
            phaseBlueScore=PhaseType(crewLive,"0",-.29f,.75f,2.42f,.158f,Wave,false,true);
            phaseRedScore=PhaseType(crewLive,"0",.29f,.75f,2.42f,.158f,Ember,false,true);
            liveClock=PhaseType(crewLive,"",0,.76f,2.42f,.104f,Chalk,false,true);
            // Player vitals + radio input stay at the lower-left edge. Event identity appears briefly only.
            int local=lanSync.LocalTeam<1?0:1;
            tab.Strip(-.70f,-.69f,.75f,.118f,.040f,2.49f,Night,SideDeep(local));
            tab.Crest(local,-.985f,-.69f,.105f,2.45f,SideHi(local),SideLo(local));
            liveSelf=PhaseType(crewLive,"",-.675f,-.69f,2.42f,.072f,Chalk);
            phaseSeat=PhaseType(crewLive,"",-.724f,-.82f,2.42f,.056f,SideHi(local));
            Seal(tab);
            phaseHudTeam=local;
            phasePoint=CrewRoot("Confirmed scoring pulse",crewLive);
            var sc=Sheet(phasePoint,"Score call"); sc.Strip(0,0,.80f,.111f,.056f,0,Night,N2);
            sc.Line(-.39f,-.060f,.39f,-.060f,.010f,-.015f,Wave,Pink);Seal(sc);
            pointText=PhaseType(phasePoint,"",0,0,-.04f,.071f,Chalk,false,true);
            phasePoint.localPosition=new Vector3(0,.565f,2.46f);phasePoint.gameObject.SetActive(false);
            phaseEvent=CrewRoot("Accepted crew pulse",crewLive);
            var pulse=Sheet(phaseEvent,"Event wave");
            pulse.Strip(0,0,1.13f,.21f,.09f,0,Night,SideDeep(local));
            pulse.Strip(-.53f,0,.042f,.205f,.09f,-.015f,Lime,SideHi(local));
            for(int n=0;n<3;n++)pulse.Strip(.425f+n*.051f,0,.023f,.20f,.09f,-.012f,SideHi(local),SideLo(local));
            pulse.Line(-.52f,-.115f,.55f,-.115f,.008f,-.014f,SideHi(local),SideLo(local));
            Seal(pulse);
            PhaseType(phaseEvent,"SQUAD  //  LINK",-.035f,.050f,-.04f,.050f,Lime,false,true);
            liveCall=PhaseType(phaseEvent,"",-.035f,-.036f,-.04f,.082f,Chalk);
            phaseEvent.localPosition=new Vector3(-.34f,-.445f,2.41f);
            phaseEvent.gameObject.SetActive(false);
        }

        private bool CrewScene => selectedMode==ArenaMode.LanDuel && lanSync?.CurrentRoom!=null &&
            (flowState==FlowState.OnlineRoomWait||flowState==FlowState.Countdown||flowState==FlowState.Playing||flowState==FlowState.Summary);
        private void TickCrew(bool paused){
            var r=lanSync?.CurrentRoom;bool on=CrewScene&&(flowState==FlowState.Playing||flowState==FlowState.Countdown);
            stage.SetMatchdayScoreVisible(on || flowState == FlowState.Title || flowState == FlowState.ModeSelect);
            if(flowState==FlowState.Summary && phaseResultIntro){
                float f=Mathf.Clamp01((Time.unscaledTime-phaseFinalAt)/.28f);
                phaseResultIntro.localPosition=new Vector3(-.08f*(1-f)*(1-f),0,0);
            }
            if(isDesktop && on && !phaseStadium)BuildDesktopStadium();
            if(phaseStadium && phaseStadium.gameObject.activeSelf!=on)phaseStadium.gameObject.SetActive(on);
            if(!on){lastBlue=lastRed=-1;pointUntil=0;if(crewLive && crewLive.gameObject.activeSelf)crewLive.gameObject.SetActive(false);crewHeld=true;return;}
            if(crewLive && phaseHudTeam!=lanSync.LocalTeam){
                crewLive.gameObject.SetActive(false);Destroy(crewLive.gameObject);crewLive=null;
            }
            if(!crewLive){BuildCrewLive();crewLive.gameObject.SetActive(false);phaseEventSerial=-1;}
            bool entering=!crewLive.gameObject.activeSelf;crewLive.gameObject.SetActive(true);
            var v=view.transform;var flat=Vector3.ProjectOnPlane(v.forward,Vector3.up);
            if(flat.sqrMagnitude>.01f){
                Quaternion target=Quaternion.LookRotation(flat,Vector3.up);
                crewLive.position=v.position;crewLive.rotation=entering?target:Quaternion.Slerp(crewLive.rotation,target,Mathf.Clamp01(Time.unscaledDeltaTime*6f));
            }
            bool press=false;
            if(isDesktop)press=Input.GetKey(KeyCode.F);
            else{var left=InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);press=IsTracked(left)&&left.TryGetFeatureValue(CommonUsages.primary2DAxisClick,out bool b)&&b;}
            if(press&&!crewHeld&&!paused&&Application.isFocused&&r.state=="PLAYING"&&!IsOnlineDead)lanSync.SendCrewCall();crewHeld=press;
            if(Time.unscaledTime<crewPaintAt && !entering)return;crewPaintAt=Time.unscaledTime+.10f;
            if(lastBlue>=0 && lastRed>=0 && (r.blueScore>lastBlue || r.redScore>lastRed)){
                int t=r.blueScore>lastBlue?0:1;
                pointText.text=SideCode(t)+"   +"+(t==0?r.blueScore-lastBlue:r.redScore-lastRed)+"  /  得分";
                pointText.color=SideHi(t);pointUntil=Time.unscaledTime+1.45f;
            }
            lastBlue=r.blueScore;lastRed=r.redScore;
            bool pointLive=Time.unscaledTime<pointUntil; if(phasePoint.gameObject.activeSelf!=pointLive)phasePoint.gameObject.SetActive(pointLive);
            phaseBlueScore.text=r.blueScore.ToString(); phaseRedScore.text=r.redScore.ToString();
            liveClock.text=paused?"暂停":r.state=="COUNTDOWN"?"T–"+Mathf.CeilToInt(r.countdown):r.overtime?"加时":TimeSpan.FromSeconds(Math.Max(0,Math.Ceiling(r.timeLeft))).ToString(@"mm\:ss");
            var me=CrewSeat(r,lanSync.LocalSlot);string input=isDesktop?"F":"左摇杆按下";
            liveSelf.text=(me==null?"等待席位":(me.team==0?"蓝 ":"红 ")+(me.slot%3+1)+"  /  "+(!me.alive?"复活中":"护盾 "+me.shieldHp));
            bool teammate=false;if(r.players!=null)foreach(var p in r.players)
                if(p!=null&&p.id!=lanSync.LocalId&&p.team==lanSync.LocalTeam&&p.online&&!p.isBot){teammate=true;break;}
            var activeCall = lanSync.HasCrewCall ? lanSync.CrewCall : null;
            var caller = activeCall == null ? null : Array.Find(r.players ?? Array.Empty<RoomPlayerDto>(), p => p != null && p.id == activeCall.actor);
            string who = activeCall?.actor == lanSync.LocalId ? "你" : caller == null ? "队友" : CrewName(caller.name);
            string hint = lanSync.CurrentCrewAction switch {
                ArenaLanSync.CrewAction.Respond => input + "  /  回应" + who,
                ArenaLanSync.CrewAction.Waiting => "已呼叫 · 等待接应",
                ArenaLanSync.CrewAction.Acknowledged => "已接应",
                _ => input + "  /  请求接应"
            };
            phaseSeat.text=r.state=="COUNTDOWN"?"等待开赛":paused?"等待恢复":IsOnlineDead?"队内频道只读":teammate?hint:"队内频道  /  等待队友";
            bool show=false;
            if(paused){show=true;liveCall.text=lanSync.HasRoomTraffic?"暂停 · 等待定位":"连接中断 · 正在重连";}
            else if(r.state=="COUNTDOWN"){show=true;liveCall.text="双方入场  /  "+Mathf.CeilToInt(r.countdown);}
            else if(r.state=="PLAYING"&&activeCall!=null){
                var call=activeCall;
                show=true;liveCall.text=call.kind=="ack"?who+"  已接应":call.actor==lanSync.LocalId?"已呼叫 · 等待接应":who+" 呼叫接应";
                if(call.serial!=phaseEventSerial){phaseEventSerial=call.serial;phaseEventAt=Time.unscaledTime;if(!isDesktop)SendHaptic(XRNode.LeftHand,.22f,.045f);}
            }
            if(phaseEvent.gameObject.activeSelf!=show)phaseEvent.gameObject.SetActive(show);
            // A single 7 cm slide, never a camera shake, flash or central obstruction.
            if(show){float f=Mathf.Clamp01((Time.unscaledTime-phaseEventAt)/.22f);
                phaseEvent.localPosition=new Vector3(-.34f-.07f*(1-f)*(1-f),-.445f,2.41f);}
        }

        private void ShowCrewReceipt(){
            var r=lanSync.CurrentRoom;
            if(crewReceipt)Destroy(crewReceipt.gameObject);
            foreach(var b in summaryButtons)if(b.Body)Destroy(b.Body.gameObject);summaryButtons.Clear();
            crewReceipt=CrewRoot("PHASEBREAK / team podium",stage.Root);receiptRoster=false;
            phaseResultIntro=CrewRoot("Final reveal",crewReceipt);phaseFinalAt=Time.unscaledTime;
            int lead=r.winner, side=lead<0?lanSync.LocalTeam:lead;var hi=SideHi(side);var lo=SideLo(side);var deep=SideDeep(side);
            var g=Sheet(phaseResultIntro,"Podium vector arena");
            g.Strip(0,1.82f,3.22f,1.42f,.13f,2.72f,Night,N2);
            g.Strip(.72f,1.92f,1.71f,1.18f,.40f,2.68f,deep,Night);
            for(int n=0;n<6;n++)g.Strip(.55f+n*.14f,1.90f,.023f,.96f,.41f,2.65f,deep,lo);
            g.Crest(side,.92f,1.87f,.87f,2.63f,hi,lo);
            g.Strip(-.69f,2.39f,1.34f,.028f,.02f,2.63f,hi,lo);
            g.Line(-1.47f,1.32f,1.51f,1.32f,.009f,2.65f,hi,deep);
            Seal(g);
            PhaseType(phaseResultIntro,"PICO ARENA   /   FINAL SIGNAL",-.84f,2.30f,2.60f,.073f,hi,false,true);
            receiptTag=PhaseType(phaseResultIntro,lead<0?"DRAW":SideCode(lead),-.70f,2.05f,2.60f,.264f,Chalk,false,true);
            string perspective=lead<0?"双方平局":lead==lanSync.LocalTeam?"本队胜出":"对手胜出";
            PhaseType(phaseResultIntro,perspective, -.71f,1.82f,2.60f,.129f,hi);
            receiptScore=PhaseType(phaseResultIntro,r.blueScore+"   :   "+r.redScore,-.70f,1.60f,2.60f,.197f,Chalk,false,true);
            PhaseType(phaseResultIntro,"蓝 / VECTOR     红 / RIFT",-.69f,1.415f,2.60f,.060f,Grey);
            receiptDetail=PhaseType(phaseResultIntro,"",0,1.202f,2.60f,.077f,Chalk);
            summaryButtons.Add(PhaseButton(crewReceipt,"切换队报",-.59f,.888f,.84f,side,()=>{receiptRoster=!receiptRoster;PaintCrewReceipt();}));
            summaryButtons.Add(PhaseButton(crewReceipt,"离开房间",.59f,.888f,.84f,-1,LeaveOnlineRoomToBrowse));
            PaintCrewReceipt();PositionMenuInFrontOfPlayer(crewReceipt);
        }

        private void PaintCrewReceipt(){
            var r=lanSync?.CurrentRoom;if(r==null||!receiptDetail)return;
            if(receiptRoster){int saves=0,parries=0;if(r.players!=null)foreach(var p in r.players)if(p!=null&&p.team==lanSync.LocalTeam){saves+=p.saves;parries+=p.parries;}
                receiptDetail.text=$"救援 {saves}    弹反 {parries}" + (lastTeamSave == null ? "" : $"  /  {lastTeamSave}");}
            else receiptDetail.text="房间 "+r.code+"    /    留在本房，等待裁判下一局";
        }
    }
}
