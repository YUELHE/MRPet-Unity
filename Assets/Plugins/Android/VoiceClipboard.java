package com.mrpet.voice;

import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;

public final class VoiceClipboard {
    private VoiceClipboard() {}

    public static String readText(Context context) {
        ClipboardManager clipboard = context.getSystemService(ClipboardManager.class);
        if (clipboard == null) return null;

        ClipData clip = clipboard.getPrimaryClip();
        if (clip == null || clip.getItemCount() == 0) return null;

        CharSequence text = clip.getItemAt(0).getText();
        return text == null ? null : text.toString();
    }
}
