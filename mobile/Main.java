package local.suishouchuan.direct;

import android.Manifest;
import android.app.Activity;
import android.content.*;
import android.content.pm.PackageManager;
import android.net.Uri;
import android.os.*;
import android.provider.MediaStore;
import android.util.Base64;
import android.view.*;
import android.webkit.*;
import android.widget.Toast;
import java.io.*;
import java.util.*;
import org.json.JSONObject;

public class Main extends Activity {
    private WebView page;
    private ValueCallback<Uri[]> picker;
    private final Phone bridge = new Phone();
    private static final String HOME = "https://transfer.invalid/";
    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        page = new WebView(this);
        page.setOnApplyWindowInsetsListener((v,i) -> {
            v.setPadding(i.getSystemWindowInsetLeft(),i.getSystemWindowInsetTop(),i.getSystemWindowInsetRight(),i.getSystemWindowInsetBottom());
            return i;
        });
        setContentView(page);
        WebSettings prefs = page.getSettings();
        prefs.setJavaScriptEnabled(true);
        prefs.setAllowFileAccess(false);
        prefs.setAllowContentAccess(true);
        page.addJavascriptInterface(bridge, "Phone");
        page.setWebViewClient(new WebViewClient(){
            @Override public boolean shouldOverrideUrlLoading(WebView w, WebResourceRequest r) {
                return !r.getUrl().toString().equals(HOME+"index.html");
            }
            @Override public WebResourceResponse shouldInterceptRequest(WebView w, WebResourceRequest r) {
                String url = r.getUrl().toString();
                String path = r.getUrl().getLastPathSegment();
                if (url.equals(HOME+"index.html") || url.equals(HOME+"peer.js") || url.equals(HOME+"mqtt.min.js")) {
                    try {
                        return new WebResourceResponse(path.endsWith(".js")?"application/javascript":"text/html","UTF-8",getAssets().open(path));
                    } catch(IOException ignored) {}
                }
                return new WebResourceResponse("text/plain","UTF-8",null);
            }
        });
        page.setWebChromeClient(new WebChromeClient(){
            @Override public boolean onShowFileChooser(WebView w,ValueCallback<Uri[]> cb, FileChooserParams params) {
                if (picker!=null) picker.onReceiveValue(null);
                picker=cb;
                Intent i = new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE)
                    .setType("*/*").putExtra(Intent.EXTRA_ALLOW_MULTIPLE,true);
                startActivityForResult(i,2);
                return true;
            }
        });
        page.loadUrl(HOME+"index.html");
    }

    private void openScan() {
        if(checkSelfPermission(Manifest.permission.CAMERA)!=PackageManager.PERMISSION_GRANTED)
            requestPermissions(new String[]{Manifest.permission.CAMERA},1);
        else startActivityForResult(new Intent(this,Scan.class),1);
    }
    @Override public void onRequestPermissionsResult(int request,String[] names,int[] results) {
        super.onRequestPermissionsResult(request,names,results);
        if(request==1 && results.length>0 && results[0]==PackageManager.PERMISSION_GRANTED) openScan();
        else toast("未授权相机，可改用粘贴邀请");
    }
    @Override protected void onActivityResult(int req,int result,Intent data) {
        super.onActivityResult(req,result,data);
        if(req==1 && result==RESULT_OK && data!=null)
            page.evaluateJavascript("start("+JSONObject.quote(data.getStringExtra("invite"))+")",null);
        if(req==2 && picker!=null) {
            List<Uri> files=new ArrayList<>();
            if(result==RESULT_OK && data!=null) {
                ClipData clip=data.getClipData();
                if(clip!=null) for(int n=0;n<clip.getItemCount();n++) files.add(clip.getItemAt(n).getUri());
                else if(data.getData()!=null) files.add(data.getData());
            }
            files.removeIf(u->u==null || !"content".equals(u.getScheme()));
            picker.onReceiveValue(files.isEmpty()?null:files.toArray(new Uri[0]));
            picker=null;
        }
    }
    @Override protected void onDestroy(){
        page.removeJavascriptInterface("Phone");
        page.destroy();
        bridge.abort();
        super.onDestroy();
    }
    private void toast(String text){Toast.makeText(this,text,Toast.LENGTH_LONG).show();}

    public class Phone {
        private Uri pending;
        private OutputStream target;
        private long left;
        private String filename;
        @JavascriptInterface public void scan(){runOnUiThread(Main.this::openScan);}
        @JavascriptInterface public void copy(String answer){
            runOnUiThread(()->{
                getSystemService(ClipboardManager.class).setPrimaryClip(ClipData.newPlainText("随手传回码",answer));
                toast("回码已复制，请在电脑端粘贴");
            });
        }
        @JavascriptInterface public void paste(){
            runOnUiThread(()->{
                ClipData data=getSystemService(ClipboardManager.class).getPrimaryClip();
                CharSequence text=data==null?null:data.getItemAt(0).getText();
                if(text==null || text.length()>20000 || !text.toString().trim().startsWith("SC2."))
                    toast("请先复制电脑上的邀请");
                else page.evaluateJavascript("start("+JSONObject.quote(text.toString())+")",null);
            });
        }
        @JavascriptInterface public synchronized boolean begin(String name,long size) {
            abort();
            if(size<0 || name.length()>255 || name.contains("/") || name.contains("\\") || name.trim().isEmpty()
               || name.equals(".") || name.equals("..")) return false;
            try{
                ContentValues values=new ContentValues();
                values.put(MediaStore.MediaColumns.DISPLAY_NAME,name);
                values.put(MediaStore.MediaColumns.MIME_TYPE,"application/octet-stream");
                values.put(MediaStore.MediaColumns.RELATIVE_PATH,Environment.DIRECTORY_DOWNLOADS+"/随手传/");
                values.put(MediaStore.MediaColumns.IS_PENDING,1);
                pending=getContentResolver().insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI,values);
                target=getContentResolver().openOutputStream(pending);
                left=size;
                filename=name;
                if(target!=null) return true;
            }catch(Exception ignored){}
            abort();
            return false;
        }
        @JavascriptInterface public synchronized boolean write(String data) {
            try{
                byte[] block=Base64.decode(data,Base64.NO_WRAP);
                if(target==null || block.length>left) return false;
                target.write(block);
                left-=block.length;
                return true;
            }catch(Exception ignored){abort();return false;}
        }
        @JavascriptInterface public synchronized String complete() {
            try{
                if(left!=0 || target==null){abort();return "";}
                target.close();
                target=null;
                ContentValues values=new ContentValues();
                values.put(MediaStore.MediaColumns.IS_PENDING,0);
                if(getContentResolver().update(pending,values,null,null)>0){
                    Uri saved=pending;
                    pending=null;
                    try(android.database.Cursor c=getContentResolver().query(saved,new String[]{"_display_name"},null,null,null)){
                        if(c!=null && c.moveToFirst()) filename=c.getString(0);
                    }catch(Exception ignored){}
                    return filename;
                }
            }catch(Exception ignored){}
            abort();
            return "";
        }
        @JavascriptInterface public synchronized void abort(){
            try{if(target!=null)target.close();}catch(Exception ignored){}
            try{if(pending!=null)getContentResolver().delete(pending,null,null);}catch(Exception ignored){}
            target=null;pending=null;
        }
    }
}
