package org.picoarena.camera;

import android.Manifest;
import android.app.Activity;
import android.graphics.*;
import android.media.Image;
import android.opengl.*;
import android.os.*;
import android.view.*;
import android.widget.*;
import android.text.InputType;
import com.google.ar.core.*;
import com.google.ar.core.exceptions.NotYetAvailableException;
import javax.microedition.khronos.egl.EGLConfig;
import javax.microedition.khronos.opengles.GL10;
import org.opencv.core.*;
import org.opencv.android.Utils;
import org.opencv.imgproc.Imgproc;
import org.json.JSONObject;
import java.nio.ByteBuffer;
import java.util.concurrent.atomic.AtomicBoolean;

public final class Main extends Activity implements GLSurfaceView.Renderer {
    private Session session;
    private GLSurfaceView gl;
    private FrameLayout screen;
    private LinearLayout form,controls;
    private EditText server,room,pin;
    private boolean trial;
    private TextView status;
    private Button publish,layoutButton;
    private volatile MeasureScreen meter;
    private LinearLayout meterControls;
    private Button freeze,undo;
    private void refreshManual(MeasureScreen m){
        preview.setImageBitmap(m.annotated());status.setText(m.manualTitle());
        undo.setEnabled(m.frozen.count>0);
        if(m.frozen.size!=null)lastRead=m.info;
    }
    private volatile String lastRead="";
    private boolean autoMeasure;
    @Override public void dump(String pre,java.io.FileDescriptor fd,java.io.PrintWriter out,String[] args){
        MeasureScreen m=meter;
        out.println("FOLLOW "+diagnostic);
        out.println("MEASURE "+(m==null?"inactive":m.info)+" running="+running+" last="+lastRead+" hint="+status.getText().toString().replace('\n',' '));
    }
    private void measure(){
        if(feed!=null)return;
        screen.findViewWithTag("panel").setVisibility(View.GONE);
        meterControls.setVisibility(View.VISIBLE);
        meter=new MeasureScreen();freeze.setVisibility(View.VISIBLE);undo.setVisibility(View.GONE);
        status.setText("请将手机横放，对准合盖的白盒，缓慢平移");
        start();
    }
    private volatile String diagnostic="idle";
    private LinearLayout editPanel;
    private TextView measurements;
    private int step=5;
    private volatile boolean adjusting;
    private void setupLayout(){
        editPanel=new LinearLayout(this);
        editPanel.setOrientation(LinearLayout.VERTICAL);
        editPanel.setPadding(dp(10),dp(6),dp(10),dp(6));
        editPanel.setBackgroundColor(0xe6101b2b);
        screen.addView(editPanel,new FrameLayout.LayoutParams(dp(238),-2,Gravity.END|Gravity.CENTER_VERTICAL));
        measurements=text("",13,0xff83efff);editPanel.addView(measurements);
        String[] names={"宽度","长度","左右 X","前后 Z"};
        for(int i=0;i<4;i++){
            final int axis=i;
            LinearLayout row=new LinearLayout(this);row.setGravity(Gravity.CENTER_VERTICAL);
            editPanel.addView(row);
            row.addView(text(names[i],14,Color.WHITE),new LinearLayout.LayoutParams(0,-2,1));
            String dec=i==2?"左":i==3?"后":"−",inc=i==2?"右":i==3?"前":"+";
            Button minus=button(row,dec,v->feed.adjust(axis,-step));
            Button plus=button(row,inc,v->feed.adjust(axis,step));
            for(Button key:new Button[]{minus,plus})key.setLayoutParams(new LinearLayout.LayoutParams(dp(62),dp(44)));
        }
        LinearLayout line=new LinearLayout(this);editPanel.addView(line);
        button(line,"步长 5 cm",v->{step=step==5?10:step==10?1:5;((Button)v).setText("步长 "+step+" cm");});
        button(line,"回盒中心",v->feed.adjust(4,0));
        editPanel.setVisibility(View.GONE);
        layoutButton=button(controls,"调场",v->{
            if(feed==null)return;
            if(feed.pin.length()!=8){feed.adjustment="返回填写配对码后可调场";return;}
            adjusting=!adjusting;
            editPanel.setVisibility(adjusting?View.VISIBLE:View.GONE);
            layoutButton.setText(adjusting?"收起":"调场");
        });
        layoutButton.setVisibility(View.GONE);
    }
    private void showLayout(JSONObject s){
        JSONObject b=s==null?null:s.optJSONObject("box");
        boolean enabled=b!=null && ready && "WAITING".equals(s.optString("state"));
        layoutButton.setVisibility(enabled?View.VISIBLE:View.GONE);
        if(!enabled){adjusting=false;layoutButton.setText("调场");editPanel.setVisibility(View.GONE);return;}
        int total=0,confirmed=0;
        org.json.JSONArray ps=s.optJSONArray("players");
        for(int i=0;ps!=null&&i<ps.length();i++){
            JSONObject p=ps.optJSONObject(i);
            if(p!=null&&!p.optBoolean("isBot")&&"PICO".equals(p.optString("device"))){
                total++;if(p.optBoolean("located"))confirmed++;
            }
        }
        measurements.setText(String.format(java.util.Locale.ROOT,"%.2f × %.2f m   头显 %d/%d\nX %+.2f   Z %+.2f   v%d",
            s.optDouble("courtWidth"),s.optDouble("courtLength"),confirmed,total,b.optDouble("x"),b.optDouble("z"),b.optInt("rev")));
    }
    private ImageView preview;
    private volatile Feed feed;
    private volatile boolean running,reset,ready;
    private boolean requested,depth,awaitingPermission;
    private final AtomicBoolean displaying=new AtomicBoolean();
    private final Overlay overlay=new Overlay();
    private Markers markers;
    private long lastFrame,lastDetection,lastRevision;
    private String courtId="";
    private int texture,w,h;
    private final Bitmap[] buffers=new Bitmap[3];
    private int index;
    private Bitmap buffer(){
        index=(index+1)%buffers.length;
        Bitmap b=buffers[index];
        if(b==null||b.getWidth()!=w||b.getHeight()!=h)
            buffers[index]=Bitmap.createBitmap(w,h,Bitmap.Config.ARGB_8888);
        return buffers[index];
    }
    private Mat gray,yuv,rgba;
    private byte[] packed,row;
    private int dp(int n){return Math.round(getResources().getDisplayMetrics().density*n);}
    private TextView text(String label,int size,int color){
        TextView t=new TextView(this);t.setText(label);t.setTextSize(size);t.setTextColor(color);return t;
    }
    private EditText field(String hint,String def,boolean numeric){
        EditText e=new EditText(this);e.setSingleLine();e.setHint(hint);e.setHintTextColor(0xffa6b6ca);e.setTextColor(Color.WHITE);
        e.setInputType(numeric?InputType.TYPE_CLASS_NUMBER:InputType.TYPE_CLASS_TEXT|InputType.TYPE_TEXT_VARIATION_URI);
        e.setText(getPreferences(0).getString(hint,def));e.setTag(hint);form.addView(e,-1,dp(46));return e;
    }
    private Button button(LinearLayout parent,String label,View.OnClickListener listener){
        Button b=new Button(this);b.setText(label);b.setOnClickListener(listener);parent.addView(b);return b;
    }
    public void onCreate(Bundle b){
        super.onCreate(b);
        System.loadLibrary("opencv_java4");
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        screen=new FrameLayout(this);setContentView(screen);
        gl=new GLSurfaceView(this);gl.setEGLContextClientVersion(2);gl.setPreserveEGLContextOnPause(true);gl.setRenderer(this);screen.addView(gl);
        preview=new ImageView(this);preview.setScaleType(ImageView.ScaleType.FIT_CENTER);screen.addView(preview);
        status=text("同一局域网  /  导播台 → 设备 → 白盒无标记",14,0xff9ee9ed);
        status.setBackgroundColor(0xd0101b2b);status.setPadding(dp(10),dp(6),dp(10),dp(6));
        screen.addView(status,new FrameLayout.LayoutParams(-2,-2,Gravity.TOP|Gravity.START));
        controls=new LinearLayout(this);screen.addView(controls,new FrameLayout.LayoutParams(-2,-2,Gravity.BOTTOM|Gravity.CENTER_HORIZONTAL));
        button(controls,"返回",v->leave());
        button(controls,"重扫",v->{
            if(!ready && markers==null){reset=true;return;}
            new android.app.AlertDialog.Builder(this).setMessage("重扫会清除手机当前定位。请先把盒子放回原位置和方向。")
                .setPositiveButton("重扫",(d,i)->{stopLive();reset=true;}).setNegativeButton("保留",null).show();
        });
        setupLayout();
        publish=button(controls,"开始转播",v->{
            if(feed==null)return;
            if(feed.live){stopLive();return;}
            if(!ready||feed.pin.length()!=8){feed.adjustment="请完成定位并填写八位配对码";return;}
            feed.transfer="正在发送";feed.live=true;publish.setText("停止转播");
        });
        controls.setVisibility(View.GONE);
        form=new LinearLayout(this);form.setOrientation(LinearLayout.VERTICAL);
        form.setPadding(dp(18),dp(12),dp(18),dp(12));form.setBackgroundColor(0xff102237);
        form.addView(text("PicoArena   /   移动机位",22,0xff76f2ff));
        form.addView(text("裁判电脑 IPv4 和端口  ·  房间号  ·  配对码",13,0xffc5d5df));
        server=field("例如 192.168.1.20:8765","",false);
        room=field("房间号","4829",false);pin=field("八位配对码（仅预览可留空）","",true);
        meterControls=new LinearLayout(this);
        screen.addView(meterControls,new FrameLayout.LayoutParams(-2,-2,Gravity.BOTTOM|Gravity.CENTER_HORIZONTAL));
        button(meterControls,"返回",v->leave());
        freeze=button(meterControls,"定格点选",v->{if(meter!=null)meter.freezeRequested=true;});
        freeze.setTextColor(0xff81fbe7);
        undo=button(meterControls,"撤回一点",v->{MeasureScreen m=meter;if(m!=null&&m.frozen!=null){m.frozen.undo();refreshManual(m);}});
        button(meterControls,"重新测量",v->measure());
        preview.setOnTouchListener((v,event)->{
            MeasureScreen m=meter;
            if(m==null||m.frozen==null)return false;
            if(event.getActionMasked()==MotionEvent.ACTION_UP){
                float[] xy={event.getX(),event.getY()};
                android.graphics.Matrix inv=new android.graphics.Matrix();
                if(preview.getImageMatrix().invert(inv)){
                    inv.mapPoints(xy);
                    if(xy[0]>=0&&xy[0]<w&&xy[1]>=0&&xy[1]<h){
                        m.frozen.add(xy[0],xy[1]);refreshManual(m);
                    }
                }
            }
            return true;
        });
        meterControls.setVisibility(View.GONE);
        // A local launcher can prefill a trial room. Camera use and publishing
        // both require a user gesture, including when launched via an Intent.
        String host=getIntent().getStringExtra("trialHost");
        String code=getIntent().getStringExtra("trialRoom");
        String key=getIntent().getStringExtra("trialKey");
        trial=host!=null && host.matches("[0-9.]+:[0-9]{1,5}") && code!=null &&
            code.matches("[0-9]{4}") && key!=null && key.matches("[0-9]{8}");
        if(trial){
            server.setText(host);room.setText(code);pin.setText(key);
            server.setVisibility(View.GONE);room.setVisibility(View.GONE);pin.setVisibility(View.GONE);
            ((TextView)form.getChildAt(1)).setText("试拍房间 "+code+"  ·  "+host+"\n把盒子的短边朝向你，斜着拍全盒盖和两侧。");
            status.setText("已准备好 · 将白盒放在地面，合盖后点「连接并预览」");
        }
        pin.setInputType(InputType.TYPE_CLASS_NUMBER|InputType.TYPE_NUMBER_VARIATION_PASSWORD);
        button(form,"连接并预览",v->connect()).setTextColor(0xff88efff);
        if(trial)button(form,"其他房间",v->{trial=false;server.setVisibility(View.VISIBLE);room.setVisibility(View.VISIBLE);pin.setVisibility(View.VISIBLE);pin.setText("");server.setText("");((TextView)form.getChildAt(1)).setText("裁判电脑 IPv4 和端口 · 房间号 · 配对码");v.setVisibility(View.GONE);});
        else button(form,"工具 · 离线测量（无需配对）",v->measure());
        form.addView(text("画面仅在开始转播后发往该电脑。请使用可信局域网。",12,0xffccdae5));
        ScrollView panel=new ScrollView(this);panel.addView(form);
        screen.addView(panel,new FrameLayout.LayoutParams(dp(412),-2,Gravity.CENTER));
        panel.setTag("panel");
        autoMeasure=getIntent().getBooleanExtra("measure",false);
    }
    private void connect(){
        String host=server.getText().toString().trim(), code=room.getText().toString().trim(), key=pin.getText().toString().trim();
        if(!host.contains(":"))host+=":8765";
        code=code.toUpperCase(java.util.Locale.ROOT);
        if(!host.matches("[0-9]{1,3}([.][0-9]{1,3}){3}:[0-9]{1,5}")||!code.matches("[a-zA-Z0-9]{1,8}")||!key.matches("([0-9]{8})?")){
            status.setText("请核对 IP、房间号和配对码");return;
        }
        if(!trial)getPreferences(0).edit().putString((String)server.getTag(),host).putString((String)room.getTag(),code).apply();
        feed=new Feed(host,code,key);
        screen.findViewWithTag("panel").setVisibility(View.GONE);controls.setVisibility(View.VISIBLE);
        status.setText("正在开启后摄…");start();
    }
    private void stopLive(){if(feed!=null)feed.live=false;publish.setText("开始转播");}
    private void leave(){
        stopLive();running=false;gl.onPause();if(session!=null)session.pause();
        if(feed!=null)feed.close();feed=null;reset=true;ready=false;
        meter=null;meterControls.setVisibility(View.GONE);
        diagnostic="idle";showLayout(null);preview.setImageDrawable(null);controls.setVisibility(View.GONE);screen.findViewWithTag("panel").setVisibility(View.VISIBLE);
        status.setText("预览和传输已停止");gl.onResume();
    }
    public void onBackPressed(){if(feed==null&&meter==null)super.onBackPressed();else leave();}
    public void onWindowFocusChanged(boolean hasFocus){
        super.onWindowFocusChanged(hasFocus);
        if(hasFocus && (feed!=null||meter!=null) && !running && !awaitingPermission && checkSelfPermission(Manifest.permission.CAMERA)==0)start();
    }
    public void onResume(){super.onResume();gl.onResume();if(autoMeasure){autoMeasure=false;measure();}else start();}
    public void onPause(){stopLive();running=false;gl.onPause();if(session!=null)session.pause();super.onPause();}
    public void onDestroy(){if(feed!=null)feed.close();if(markers!=null)markers.close();if(session!=null)session.close();super.onDestroy();}
    public void onRequestPermissionsResult(int code,String[] p,int[] grant){
        super.onRequestPermissionsResult(code,p,grant);awaitingPermission=false;
        if(grant.length==0||grant[0]!=0){leave();status.setText("预览需要相机权限");}else if(hasWindowFocus())start();
    }
    private void start(){
        if((feed==null&&meter==null)||(meter!=null&&(meter.finished||meter.frozen!=null))||running||awaitingPermission)return;
        try{
            if(checkSelfPermission(Manifest.permission.CAMERA)!=0){awaitingPermission=true;requestPermissions(new String[]{Manifest.permission.CAMERA},1);return;}
            if(session==null){
                if(ArCoreApk.getInstance().requestInstall(this,!requested)!=ArCoreApk.InstallStatus.INSTALLED){requested=true;return;}
                session=new Session(this);
                Config cfg=session.getConfig();
                depth=session.isDepthModeSupported(Config.DepthMode.AUTOMATIC);
                if(depth)cfg.setDepthMode(Config.DepthMode.AUTOMATIC);
                session.configure(cfg);
            }
            session.resume();lastFrame=0;running=true;
        }catch(Exception e){leave();status.setText("启动失败 · "+e.getClass().getSimpleName());}
    }
    public void onSurfaceCreated(GL10 unused,EGLConfig config){
        int[] id=new int[1];GLES20.glGenTextures(1,id,0);texture=id[0];GLES20.glBindTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES,texture);
    }
    public void onSurfaceChanged(GL10 u,int width,int height){GLES20.glViewport(0,0,width,height);}
    private void copy(Image.Plane plane,int width,int height,int offset,int step){
        ByteBuffer b=plane.getBuffer();int stride=plane.getPixelStride(),base=b.position();
        for(int y=0;y<height;y++){
            b.position(base+y*plane.getRowStride());
            if(step==1&&stride==1){b.get(packed,offset,width);offset+=width;}
            else {b.get(row,0,(width-1)*stride+1);for(int x=0;x<width;x++){packed[offset]=row[x*stride];offset+=step;}}
        }
    }
    private void pixels(Image image){
        if(image.getWidth()!=w||image.getHeight()!=h){
            w=image.getWidth();h=image.getHeight();packed=new byte[w*h*3/2];row=new byte[w*2];
            if(yuv!=null){gray.release();yuv.release();rgba.release();}
            yuv=new Mat(h*3/2,w,CvType.CV_8UC1);gray=yuv.rowRange(0,h);rgba=new Mat();
        }
        Image.Plane[] planes=image.getPlanes();
        copy(planes[0],w,h,0,1);copy(planes[2],w/2,h/2,w*h,2);copy(planes[1],w/2,h/2,w*h+1,2);
        yuv.put(0,0,packed);Imgproc.cvtColor(yuv,rgba,Imgproc.COLOR_YUV2RGBA_NV21);
    }
    public void onDrawFrame(GL10 unused){
        GLES20.glClearColor(.025f,.05f,.09f,1);GLES20.glClear(GLES20.GL_COLOR_BUFFER_BIT);
        if(!running){SystemClock.sleep(25);return;}
        Feed link=feed;
        try{
            session.setCameraTextureName(texture);
            Frame f=session.update();
            if(lastFrame==f.getTimestamp()||displaying.get())return;
            lastFrame=f.getTimestamp();
            long now=SystemClock.elapsedRealtime();
            MeasureScreen ms=meter;
            if(ms!=null){
                try(Image image=f.acquireCameraImage()){
                    pixels(image);
                    com.google.ar.core.Camera lens=f.getCamera();
                    CameraIntrinsics intr=lens.getImageIntrinsics();
                    Bitmap target=buffer();Utils.matToBitmap(rgba,target);
                    String title=ms.draw(target,packed,f,lens.getPose(),intr.getFocalLength(),intr.getPrincipalPoint(),
                        lens.getTrackingState()==TrackingState.TRACKING,depth,now);
                    if(ms.finished||ms.frozen!=null){
                        if(ms.finished)lastRead=ms.info;
                        running=false;
                    }
                    displaying.set(true);
                    runOnUiThread(()->{
                        if(meter==ms){
                            preview.setImageBitmap(target);status.setText(title);
                            if(ms.finished||ms.frozen!=null){
                                if(session!=null)session.pause();
                                freeze.setVisibility(View.GONE);
                                if(ms.frozen!=null){undo.setVisibility(View.VISIBLE);undo.setEnabled(false);}
                            }
                        }
                        displaying.set(false);
                    });
                }catch(NotYetAvailableException ignored){}
                return;
            }
            if(link==null)return;
            JSONObject snap=link.snapshot;
            String id=snap==null?"":snap.optString("anchorId");
            com.google.ar.core.Camera cam=f.getCamera();
            boolean tracking=cam.getTrackingState()==TrackingState.TRACKING;
            boolean fresh=snap!=null&&now-link.received<500;
            boolean retain=markers!=null && markers.box!=null;
            if(reset || (fresh&&!id.equals(courtId)) || (!retain&&(!tracking||!fresh||link.revision!=lastRevision))){
                if(markers!=null)markers.close();
                markers=null;ready=false;link.live=false;reset=false;courtId=id;lastRevision=link.revision;
            }
            try(Image image=f.acquireCameraImage()){
                pixels(image);
                CameraIntrinsics intr=cam.getImageIntrinsics();
                float[] focus=intr.getFocalLength(),center=intr.getPrincipalPoint();
                Pose pose=cam.getPose();
                if(tracking&&fresh){
                    if(markers==null)markers=new Markers(new Court((float)snap.getDouble("courtWidth"),(float)snap.getDouble("courtLength"),(float)snap.getDouble("midZ")),snap.optJSONObject("box"));
                    JSONObject layout=snap.optJSONObject("box");
                    if(layout!=null)markers.court.layout((float)snap.getDouble("courtWidth"),(float)snap.getDouble("courtLength"),
                        (float)layout.getDouble("x"),(float)layout.getDouble("z"));
                    if(now-lastDetection>120){
                        markers.detect(session,gray,packed,pose,focus[0],focus[1],center[0],center[1],now);
                        lastDetection=now;
                    }
                }
                if((!tracking||!fresh)&&markers!=null)markers.interrupted();
                boolean scanning=tracking&&fresh&&markers!=null&&markers.scanning();

                ready=tracking&&fresh&&markers!=null&&markers.aligned();
                Bitmap bmp=buffer();
                Utils.matToBitmap(rgba,bmp);
                if(scanning)markers.drawGuide(bmp);
                String hint=!fresh?link.message+" · 等待有效场地":!tracking?"先扫一下周围地面，再慢慢移向盒盖":markers.hint;
                if(ready){
                    Image dep=null;
                    try{
                        if(depth)try{dep=f.acquireDepthImage16Bits();}catch(NotYetAvailableException ignored){}
                        overlay.render(bmp,pose.inverse().compose(markers.correction()),markers,focus,center,snap,dep,!link.live||adjusting);
                    }finally{if(dep!=null)dep.close();}
                    link.upload(bmp,id,now,snap.has("box")?snap.getJSONObject("box").getInt("rev"):0);
                }else link.live=false;
                if(markers!=null && markers.box!=null && !ready && fresh && tracking && !scanning && markers.hasAnchor())
                    hint="等待本地锚点恢复 · 暂勿移盒";
                if(ready&&link.live)hint="已锁定 · 可移动跟拍";
                diagnostic="tracking="+tracking+" fresh="+fresh+" ready="+ready+" image="+w+"x"+h+" "+
                    (markers==null?"waiting":markers.diagnostic())+" live="+link.live+" sent="+link.sent;
                String label="#"+link.code+"   "+(!link.adjustment.isEmpty()?link.adjustment:link.pending>0?"调整中…":hint)+"   "+(link.live?link.transfer:link.transfer.startsWith("配对")?link.transfer:"本机预览");
                displaying.set(true);
                runOnUiThread(()->{
                    if(feed==link&&running){
                        publish.setVisibility(scanning?View.GONE:View.VISIBLE);
                        preview.setImageBitmap(bmp);showLayout(snap);status.setText(label);publish.setEnabled(ready);
                        publish.setText(link.live?"停止转播":"开始转播");
                    }
                    displaying.set(false);
                });
            }catch(NotYetAvailableException ignored){}
        }catch(Exception err){
            running=false;runOnUiThread(()->{leave();status.setText("预览中断 · "+err.getClass().getSimpleName());});
            android.util.Log.e("ArenaCamera","frame error",err);
        }
    }
}
