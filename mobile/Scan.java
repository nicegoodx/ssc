package local.suishouchuan.direct;

import android.app.Activity;
import android.content.Intent;
import android.hardware.Camera;
import android.os.Bundle;
import android.graphics.Color;
import android.view.*;
import android.widget.*;
import com.google.zxing.*;
import com.google.zxing.common.HybridBinarizer;
import com.google.zxing.qrcode.QRCodeReader;
import java.util.*;
import java.util.concurrent.Executors;
import java.util.concurrent.ExecutorService;

@SuppressWarnings("deprecation")
public class Scan extends Activity implements SurfaceHolder.Callback {
    private Camera camera;
    private SurfaceView preview;
    private final ExecutorService decoding=Executors.newSingleThreadExecutor();
    private final QRCodeReader reader=new QRCodeReader();
    @Override protected void onCreate(Bundle state){
        super.onCreate(state);
        FrameLayout box=new FrameLayout(this);
        preview=new SurfaceView(this);
        box.addView(preview);
        TextView prompt=new TextView(this);
        prompt.setText("扫描电脑“跨网直传”的二维码\n请让二维码占据画面中央");
        prompt.setGravity(Gravity.CENTER);
        prompt.setPadding(20,100,20,36);
        prompt.setTextSize(17);
        prompt.setTextColor(Color.WHITE);
        prompt.setBackgroundColor(0xb0112f33);
        box.addView(prompt,new FrameLayout.LayoutParams(-1,-2,Gravity.TOP));
        setContentView(box);
        preview.getHolder().addCallback(this);
    }
    private void startCamera(){
        if(camera!=null || !preview.getHolder().getSurface().isValid())return;
        try{
            camera=Camera.open();
            Camera.Parameters p=camera.getParameters();
            Camera.Size best=Collections.min(p.getSupportedPreviewSizes(),Comparator.comparingInt(s->Math.abs(s.width-1920)+Math.abs(s.height-1080)));
            p.setPreviewSize(best.width,best.height);
            if(p.getSupportedFocusModes().contains(Camera.Parameters.FOCUS_MODE_CONTINUOUS_PICTURE))
                p.setFocusMode(Camera.Parameters.FOCUS_MODE_CONTINUOUS_PICTURE);
            camera.setParameters(p);
            camera.setDisplayOrientation(90);
            camera.setPreviewDisplay(preview.getHolder());
            camera.startPreview();
            next();
        }catch(Exception ex){
            Toast.makeText(this,"无法打开相机，请改用粘贴邀请",Toast.LENGTH_LONG).show();
            finish();
        }
    }
    private void next(){
        if(camera==null || isFinishing())return;
        camera.setOneShotPreviewCallback((raw,cam)->{
            Camera.Size size=cam.getParameters().getPreviewSize();
            decoding.execute(()->{
                try{
                    int side=Math.min(size.width,size.height);
                    PlanarYUVLuminanceSource src=new PlanarYUVLuminanceSource(raw,size.width,size.height,
                        (size.width-side)/2,(size.height-side)/2,side,side,false);
                    String text=reader.decode(new BinaryBitmap(new HybridBinarizer(src))).getText();
                    if(text.startsWith("SC2.") && text.length()<20000){
                        runOnUiThread(()->{setResult(RESULT_OK,new Intent().putExtra("invite",text));finish();});
                        return;
                    }
                }catch(Exception ignored){}
                preview.postDelayed(this::next,80);
            });
        });
    }
    public void surfaceCreated(SurfaceHolder holder){startCamera();}
    public void surfaceChanged(SurfaceHolder holder,int format,int w,int h){}
    public void surfaceDestroyed(SurfaceHolder holder){release();}
    private void release(){if(camera!=null){camera.setOneShotPreviewCallback(null);camera.release();camera=null;}}
    @Override protected void onResume(){super.onResume();startCamera();}
    @Override protected void onPause(){release();super.onPause();}
    @Override protected void onDestroy(){decoding.shutdownNow();super.onDestroy();}
}
