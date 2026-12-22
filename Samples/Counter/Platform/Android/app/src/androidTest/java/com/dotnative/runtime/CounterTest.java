package com.dotnative.runtime;

import android.test.ActivityInstrumentationTestCase2;
import android.view.View;
import android.view.ViewGroup;
import android.widget.TextView;
import android.widget.Button;
import android.os.SystemClock;

/** End-to-end JNI → C# State → binary diff → Taffy → Android native controls. */
@SuppressWarnings("deprecation")
public final class CounterTest extends ActivityInstrumentationTestCase2<NativeHost> {
    public CounterTest(){super(NativeHost.class);}
    private View find(View view,String text){
        if(view instanceof TextView && ((TextView)view).getText().toString().equals(text))return view;
        if(view instanceof ViewGroup){ViewGroup group=(ViewGroup)view;for(int i=0;i<group.getChildCount();i++){View v=find(group.getChildAt(i),text);if(v!=null)return v;}}
        return null;
    }
    private View awaitText(String text){
        View[] found={null};long deadline=SystemClock.uptimeMillis()+5000;
        while(found[0]==null && SystemClock.uptimeMillis()<deadline){
            getInstrumentation().runOnMainSync(()->found[0]=find(getActivity().getWindow().getDecorView(),text));
            if(found[0]==null)SystemClock.sleep(16);
        }
        assertNotNull("Missing native text: "+text,found[0]);return found[0];
    }
    public void testCounterAndStableControls(){
        getActivity();
        View label=awaitText("Count: 0");View increment=awaitText("Increment");View reset=awaitText("Reset");
        assertTrue(increment instanceof Button);
        assertEquals(android.graphics.Color.BLACK,((TextView)label).getCurrentTextColor());
        assertEquals(android.graphics.Color.WHITE,((TextView)increment).getCurrentTextColor());
        for(int i=1;i<=3;i++){
            getInstrumentation().runOnMainSync(()->increment.performClick());
            assertSame("The count label must retain native identity",label,awaitText("Count: "+i));
            assertSame(increment,awaitText("Increment"));
        }
        getInstrumentation().runOnMainSync(()->reset.performClick());
        assertSame(label,awaitText("Count: 0"));
        for(int i=1;i<=3;i++){
            getInstrumentation().runOnMainSync(()->increment.performClick());awaitText("Count: "+i);
        }
        // The current native runtime owns one session per process. Exercise
        // scrolling in this activity rather than starting a second session.
        verifyHorizontalScrollExtentAndAxisReplacement();
        verifyBoxIsReusedAndRedrawn();
        SystemClock.sleep(100);
        try(java.io.FileOutputStream file=getActivity().openFileOutput("counter.png",0)){
            android.graphics.Bitmap screenshot=getInstrumentation().getUiAutomation().takeScreenshot();
            assertNotNull(screenshot);screenshot.compress(android.graphics.Bitmap.CompressFormat.PNG,100,file);
        }catch(java.io.IOException error){throw new AssertionError(error);}
    }
    private void verifyHorizontalScrollExtentAndAxisReplacement() {
        getActivity();
        getInstrumentation().runOnMainSync(() -> {
            NativeHost host=getActivity();
            ViewGroup scroll=(ViewGroup)host.create(900001,4);
            View child=host.create(900002,1);
            host.attach(scroll,child);
            host.frame(child,0,0,600,50);
            host.scrollPolicy(scroll,true,1);
            int width=Math.round(100*host.getResources().getDisplayMetrics().density);
            int height=Math.round(80*host.getResources().getDisplayMetrics().density);
            scroll.measure(View.MeasureSpec.makeMeasureSpec(width,View.MeasureSpec.EXACTLY),
                View.MeasureSpec.makeMeasureSpec(height,View.MeasureSpec.EXACTLY));
            scroll.layout(0,0,width,height);
            assertTrue(scroll.getChildAt(0) instanceof android.widget.HorizontalScrollView);
            android.widget.HorizontalScrollView horizontal=(android.widget.HorizontalScrollView)scroll.getChildAt(0);
            ViewGroup document=(ViewGroup)horizontal.getChildAt(0);
            assertSame(child,document.getChildAt(0));
            assertTrue(document.getMeasuredWidth()>width);
            horizontal.scrollTo(width,0);
            assertTrue(horizontal.getScrollX()>0);
            host.scrollPolicy(scroll,false,0);
            assertTrue(scroll.getChildAt(0) instanceof androidx.core.widget.NestedScrollView);
            assertSame(child,((ViewGroup)((ViewGroup)scroll.getChildAt(0)).getChildAt(0)).getChildAt(0));
            host.scrollPolicy(scroll,true,1);
            assertSame(child,((ViewGroup)((ViewGroup)scroll.getChildAt(0)).getChildAt(0)).getChildAt(0));
        });
    }
    private static final float[] IDENTITY={1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1};
    private static int pixel(View view,int x,int y){
        android.graphics.Bitmap bitmap=android.graphics.Bitmap.createBitmap(view.getWidth(),view.getHeight(),android.graphics.Bitmap.Config.ARGB_8888);
        view.draw(new android.graphics.Canvas(bitmap));int color=bitmap.getPixel(x,y);bitmap.recycle();return color;
    }
    /** Every property of a new node ends in the same box: one drawable has to serve them all. */
    private void verifyBoxIsReusedAndRedrawn() {
        getInstrumentation().runOnMainSync(() -> {
            NativeHost host=getActivity();
            for(int kind : new int[]{1,3}){
                View view=host.create(900010+kind,kind);
                host.configure(view,"",0,0,0,0,0xffff0000,0,0xff000000,14);
                android.graphics.drawable.Drawable box=view.getBackground();
                assertNotNull(box);
                view.measure(View.MeasureSpec.makeMeasureSpec(60,View.MeasureSpec.EXACTLY),View.MeasureSpec.makeMeasureSpec(40,View.MeasureSpec.EXACTLY));
                view.layout(0,0,60,40);
                assertEquals(0xffff0000,pixel(view,30,20));
                host.gradient(view,new float[0],new int[0],0,0,0,0,0);
                host.visual(view,new float[]{1,0,0,0,0,0,0,1,1,0},0,0,false);
                host.decoration(view,new float[8],new int[4],new int[4]);
                host.projection(view,IDENTITY);
                assertSame("creating a node must not replace its drawable",box,view.getBackground());
                assertEquals(0xffff0000,pixel(view,30,20));

                host.configure(view,"",0,0,0,0,0xff0000ff,0,0xff000000,14);
                assertEquals(0xff0000ff,pixel(view,30,20));
                host.gradient(view,new float[]{0,1},new int[]{0xff00ff00,0xff00ff00},1,0,0,1,0);
                assertEquals(0xff00ff00,pixel(view,30,20));
                host.gradient(view,new float[0],new int[0],0,0,0,0,0);
                assertEquals(0xff0000ff,pixel(view,30,20));
                assertEquals(0xff0000ff,pixel(view,0,0));
                host.decoration(view,new float[]{20,20,20,20,0,0,0,0},new int[4],new int[4]);
                assertEquals("a corner radius must reshape the box",0,pixel(view,0,0));
                assertEquals(0xff0000ff,pixel(view,30,20));

                float shift=30/host.getResources().getDisplayMetrics().density;
                float[] moved=IDENTITY.clone();moved[12]=shift;
                host.projection(view,moved);
                assertEquals("a projection must move the box",0,pixel(view,10,20));
                host.projection(view,IDENTITY);
                assertEquals("identity must clear an earlier projection",0xff0000ff,pixel(view,10,20));
                assertSame(box,view.getBackground());
            }
            // The rasterized shadow is cached in the reused drawable and must follow its color.
            View parent=host.create(900020,1),card=host.create(900021,1);
            host.attach(parent,card);host.frame(card,10,10,20,20);
            host.visual(parent,new float[]{1,0,0,0,0,0,0,1,1,0},0,0,false);
            host.configure(card,"",0,0,0,0,0xffffffff,0,0xff000000,14);
            int size=Math.round(60*host.getResources().getDisplayMetrics().density);
            parent.measure(View.MeasureSpec.makeMeasureSpec(size,View.MeasureSpec.EXACTLY),View.MeasureSpec.makeMeasureSpec(size,View.MeasureSpec.EXACTLY));
            parent.layout(0,0,size,size);
            int x=Math.round(20*host.getResources().getDisplayMetrics().density),y=Math.round(33*host.getResources().getDisplayMetrics().density);
            assertEquals(0,pixel(parent,x,y));
            host.visual(card,new float[]{1,0,0,0,6,0,0,1,1,0},0,0xffff0000,false);
            assertEquals(0xffff0000,pixel(parent,x,y));
            host.visual(card,new float[]{1,0,0,0,6,0,0,1,1,0},0,0xff00ff00,false);
            assertEquals(0xff00ff00,pixel(parent,x,y));
        });
    }
}
