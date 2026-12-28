package org.picoarena.camera;
import android.os.SystemClock;
import android.graphics.Bitmap;
import org.json.JSONObject;
import java.io.*;
import java.net.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicBoolean;

// No player slot. Layout edits require the per-room camera PIN and a matching revision.
final class Feed {
    final String base,code,pin;
    volatile boolean open=true,live;
    volatile String message="连接中",transfer="";
    volatile JSONObject snapshot;
    volatile long received, revision;
    private volatile HttpURLConnection stream;
    private final AtomicBoolean busy=new AtomicBoolean();
    private final ExecutorService sender=Executors.newSingleThreadExecutor();
    private long last;
    volatile long sent;
    private long measuredAt,measuredCount;
    volatile String adjustment="";
    volatile int pending;
    private final ExecutorService editor=Executors.newSingleThreadExecutor();
    synchronized void adjust(final int axis,final int cm){
        JSONObject start=snapshot;
        if(start==null||!start.has("box")||!"WAITING".equals(start.optString("state")))return;
        if(pin.length()!=8){adjustment="请返回填写八位配对码";return;}
        if(pending>=6)return;
        final String id=start.optString("anchorId");pending++;
        editor.execute(()->{
            HttpURLConnection c=null;
            try{
                JSONObject sn=snapshot;
                if(!open||sn==null||!id.equals(sn.optString("anchorId")))return;
                JSONObject box=sn.getJSONObject("box");
                int rev=box.getInt("rev");
                double[] v={sn.getDouble("courtWidth"),sn.getDouble("courtLength"),box.getDouble("x"),box.getDouble("z")};
                if(axis==4){v[2]=0;v[3]=0;}else v[axis]+=cm*.01;
                JSONObject body=new JSONObject().put("anchorId",id).put("rev",rev).put("width",v[0]).put("length",v[1]).put("x",v[2]).put("z",v[3]);
                byte[] data=body.toString().getBytes("UTF-8");
                c=connect("/api/rooms/"+code+"/box-layout");
                c.setDoOutput(true);c.setRequestProperty("X-Camera-Pin",pin);c.setRequestProperty("Content-Type","application/json");
                c.setFixedLengthStreamingMode(data.length);
                try(OutputStream os=c.getOutputStream()){os.write(data);}
                int status=c.getResponseCode();
                try(BufferedReader reader=new BufferedReader(new InputStreamReader(status==200?c.getInputStream():c.getErrorStream(),"UTF-8"))){
                    JSONObject reply=new JSONObject(reader.readLine());
                    if(status!=200){adjustment=reply.optString("error","调场失败");return;}
                    int goal=reply.getJSONObject("box").getInt("rev");
                    long deadline=SystemClock.elapsedRealtime()+1200;
                    while(open && SystemClock.elapsedRealtime()<deadline){
                        JSONObject seen=snapshot;
                        if(seen!=null && id.equals(seen.optString("anchorId")) && seen.getJSONObject("box").getInt("rev")>=goal){adjustment="";return;}
                        SystemClock.sleep(15);
                    }
                    adjustment="等待服务器同步";
                }
            }catch(Exception e){adjustment="调场连接失败，请核对网络";}
            finally{if(c!=null)c.disconnect();synchronized(this){pending--;}}
        });
    }
    Feed(String host,String code,String pin){
        this.base="http://"+host;this.code=code;this.pin=pin;
        new Thread(this::read,"arena-view").start();
    }
    HttpURLConnection connect(String path)throws Exception{
        HttpURLConnection c=(HttpURLConnection)new URL(base+path).openConnection(Proxy.NO_PROXY);
        c.setConnectTimeout(1800);c.setReadTimeout(2000);c.setInstanceFollowRedirects(false);return c;
    }
    private void read(){
        while(open){
            try{
                stream=connect("/api/stream?code="+code);
                try(BufferedReader r=new BufferedReader(new InputStreamReader(stream.getInputStream(),"UTF-8"))){
                    String line;
                    while(open&&(line=r.readLine())!=null){
                        if(!line.startsWith("data:"))continue;
                        JSONObject next=new JSONObject(line.substring(5));
                        if(!code.equals(next.optString("code"))||!next.optBoolean("touchCourt")||next.optDouble("courtWidth",0)<2||next.optDouble("courtLength",0)<3){
                            message="请核对房号，启用盒子标定或地贴"; invalidate();continue;
                        }
                        if(snapshot!=null&&!snapshot.optString("anchorId").equals(next.optString("anchorId")))invalidate();
                        snapshot=next;received=SystemClock.elapsedRealtime();message="已连接";
                    }
                }
            }catch(Exception ex){message="连接中断 · 正在重试";}
            finally{invalidate();if(stream!=null)stream.disconnect();}
            if(open)SystemClock.sleep(650);
        }
    }
    void invalidate(){if(snapshot!=null)revision++;snapshot=null;live=false;}
    void close(){open=false;live=false;sender.shutdown();editor.shutdown();if(stream!=null)new Thread(stream::disconnect).start();}
    void upload(Bitmap bmp,String anchor,long now,int version){
        if(!open||!live||now-last<30||!busy.compareAndSet(false,true))return;
        last=now;
        Bitmap frame=bmp.copy(Bitmap.Config.ARGB_8888,false);
        sender.execute(()->{
            HttpURLConnection c=null;
            try{
                if(!live||!open)return;
                ByteArrayOutputStream data=new ByteArrayOutputStream();
                frame.compress(Bitmap.CompressFormat.JPEG,82,data);
                c=connect("/api/mobile?code="+code);
                c.setDoOutput(true);c.setFixedLengthStreamingMode(data.size());
                c.setRequestProperty("X-Layout",String.valueOf(version));c.setRequestProperty("Content-Type","image/jpeg");c.setRequestProperty("X-Court",anchor);
                c.setRequestProperty("X-Camera-Pin",pin);
                try(OutputStream os=c.getOutputStream()){data.writeTo(os);}
                int status=c.getResponseCode();
                if(status==409 && version>0)return;
                if(status!=200 && version>0 && snapshot!=null && snapshot.optJSONObject("box")!=null && snapshot.optJSONObject("box").optInt("rev")!=version)return;
                if(status!=200){transfer="配对失效 · 返回重填 "+status;live=false;return;}
                try(InputStream is=c.getInputStream()){while(is.read()!=-1){}}
                sent++;
                long completed=SystemClock.elapsedRealtime();
                if(measuredAt==0||completed-measuredAt>3000){
                    measuredCount=sent;measuredAt=completed;transfer="转播中";
                }else if(completed-measuredAt>=1000){
                    transfer="转播中 · "+Math.round(1000.0*(sent-measuredCount)/(completed-measuredAt))+" 帧/秒";
                    measuredAt=completed;measuredCount=sent;
                }
            }catch(Exception ex){transfer="发送超时 · 重试中";}
            finally{if(c!=null)c.disconnect();frame.recycle();busy.set(false);}
        });
    }
}
