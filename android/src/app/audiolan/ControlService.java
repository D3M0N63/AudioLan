package app.audiolan;

import android.accessibilityservice.AccessibilityService;
import android.accessibilityservice.GestureDescription;
import android.graphics.Path;
import android.os.Bundle;
import android.view.accessibility.AccessibilityEvent;
import android.view.accessibility.AccessibilityNodeInfo;

// Permite que una PC (con el permiso del dueño) toque, deslice y escriba en este celular. Solo actúa mientras hay una sesión de control aceptada.
public class ControlService extends AccessibilityService {
    static volatile ControlService instance;
    static boolean enabled() { return instance != null; }

    @Override public void onAccessibilityEvent(AccessibilityEvent e) { }
    @Override public void onInterrupt() { }
    @Override protected void onServiceConnected() { instance = this; }
    @Override public boolean onUnbind(android.content.Intent i) { instance = null; return super.onUnbind(i); }

    private void stroke(float x1, float y1, float x2, float y2, long ms) {
        Path p = new Path(); p.moveTo(x1, y1); if (x1 != x2 || y1 != y2) p.lineTo(x2, y2); else p.lineTo(x1 + 0.01f, y1);
        dispatchGesture(new GestureDescription.Builder().addStroke(new GestureDescription.StrokeDescription(p, 0, Math.max(1, ms))).build(), null, null);
    }

    void tap(float x, float y) { stroke(x, y, x, y, 50); }
    void longPress(float x, float y) { stroke(x, y, x, y, 700); }
    void swipe(float x1, float y1, float x2, float y2, long ms) { stroke(x1, y1, x2, y2, ms); }
    void back() { performGlobalAction(GLOBAL_ACTION_BACK); }
    void home() { performGlobalAction(GLOBAL_ACTION_HOME); }
    void recents() { performGlobalAction(GLOBAL_ACTION_RECENTS); }
    void notifications() { performGlobalAction(GLOBAL_ACTION_NOTIFICATIONS); }

    private AccessibilityNodeInfo focused() { AccessibilityNodeInfo n = findFocus(AccessibilityNodeInfo.FOCUS_INPUT); return n != null && n.isEditable() ? n : null; }

    private void setText(AccessibilityNodeInfo n, String t) {
        Bundle b = new Bundle(); b.putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, t); n.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, b);
    }

    // Escribe un carácter al final del campo de texto enfocado.
    boolean typeChar(char c) {
        AccessibilityNodeInfo n = focused(); if (n == null) return false;
        CharSequence cur = n.getText(); if (n.isShowingHintText()) cur = ""; setText(n, (cur == null ? "" : cur.toString()) + c); return true;
    }
    boolean backspace() {
        AccessibilityNodeInfo n = focused(); if (n == null) return false;
        CharSequence cur = n.getText(); if (cur == null || cur.length() == 0 || n.isShowingHintText()) return true; setText(n, cur.subSequence(0, cur.length() - 1).toString()); return true;
    }
    boolean enter() {
        AccessibilityNodeInfo n = focused(); if (n == null) return false;
        return n.performAction(android.view.accessibility.AccessibilityNodeInfo.AccessibilityAction.ACTION_IME_ENTER.getId());
    }
    boolean paste() { AccessibilityNodeInfo n = focused(); return n != null && n.performAction(AccessibilityNodeInfo.ACTION_PASTE); }
}
