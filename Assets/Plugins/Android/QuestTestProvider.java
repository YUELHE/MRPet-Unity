package com.mrpet.test;

import android.content.ContentProvider;
import android.content.ContentValues;
import android.database.Cursor;
import android.net.Uri;
import android.os.Binder;
import android.os.Bundle;
import android.os.SystemClock;
import org.json.JSONException;
import org.json.JSONObject;
import java.util.LinkedHashMap;
import java.util.Map;

public final class QuestTestProvider extends ContentProvider {
    private static final int SHELL_UID = 2000;
    private static final String DUMP_PERMISSION = "android.permission.DUMP";
    private static final long READY_WINDOW_MS = 4000;
    private static final long COMMAND_TIMEOUT_MS = 65000;
    private static final int RESULT_LIMIT = 8;
    private static final Map<Integer, Bundle> results = new LinkedHashMap<>();

    private static String status = "{}";
    private static long heartbeatAt;
    private static long commandAt;
    private static int counter;
    private static int activeId;
    private static String pending;

    @Override
    public boolean onCreate() {
        return true;
    }

    @Override
    public Bundle call(String method, String arg, Bundle extras) {
        if (Binder.getCallingUid() != SHELL_UID) {
            throw new SecurityException("MRPet QA requires the Android shell UID.");
        }
        getContext().enforceCallingPermission(DUMP_PERMISSION, "MRPet QA requires DUMP.");
        return handle(method, arg == null ? "" : arg);
    }

    private static synchronized Bundle handle(String method, String arg) {
        long now = SystemClock.elapsedRealtime();
        expire(now);
        if ("status".equals(method)) {
            Bundle response = envelope("status");
            response.putBoolean("ready", isReady(now));
            response.putInt("active_id", activeId);
            response.putString("data", status);
            return response;
        }
        if ("result".equals(method)) {
            if (!arg.matches("[1-9][0-9]{0,8}")) return error("Expected a numeric request ID.");
            int id = Integer.parseInt(arg);
            Bundle response = results.get(id);
            if (response != null) return new Bundle(response);
            if (id != activeId) return error("Unknown request ID.");
            return envelope("pending");
        }

        if (!isCommand(method) || !arg.matches("[A-Za-z0-9_-]{0,32}")) return error("Invalid test command or argument.");
        if (!isReady(now)) return error("Open MRPet and wake the headset before submitting a test.");
        if (activeId != 0) return error("A test command is already running.");
        int id = ++counter;
        try {
            pending = new JSONObject().put("id", id).put("command", method).put("argument", arg).toString();
        } catch (JSONException exception) {
            return error("Could not encode the test command.");
        }
        activeId = id;
        commandAt = now;
        Bundle response = envelope("accepted");
        response.putInt("id", id);
        return response;
    }

    public static synchronized String tick(String appStatus) {
        long now = SystemClock.elapsedRealtime();
        expire(now);
        status = appStatus;
        heartbeatAt = now;
        String request = pending;
        pending = null;
        return request;
    }

    public static synchronized void complete(int id, boolean ok, String data, String appStatus) {
        if (id != activeId) return;
        Bundle response = envelope(ok ? "ok" : "error");
        response.putString("data", data);
        remember(id, response);
        status = appStatus;
        heartbeatAt = SystemClock.elapsedRealtime();
        activeId = 0;
        pending = null;
    }

    public static synchronized void detach() {
        if (activeId != 0) remember(activeId, error("The Quest scene closed."));
        activeId = 0;
        pending = null;
        heartbeatAt = 0;
        status = "{}";
    }

    private static void expire(long now) {
        if (activeId == 0) return;
        long limit = pending == null ? COMMAND_TIMEOUT_MS : READY_WINDOW_MS;
        if (now - commandAt < limit) return;
        remember(activeId, error("The test command timed out."));
        activeId = 0;
        pending = null;
    }

    private static void remember(int id, Bundle response) {
        results.put(id, response);
        if (results.size() > RESULT_LIMIT) results.remove(results.keySet().iterator().next());
    }

    private static boolean isReady(long now) {
        return heartbeatAt > 0 && now - heartbeatAt < READY_WINDOW_MS;
    }

    private static boolean isCommand(String method) {
        switch (method) {
            case "avatar": case "play": case "hud": case "close-menu":
            case "connect": case "ask": case "event": case "idle": case "asr": case "walk":
                return true;
            default:
                return false;
        }
    }

    private static Bundle envelope(String state) {
        Bundle response = new Bundle();
        response.putString("state", state);
        return response;
    }

    private static Bundle error(String message) {
        Bundle response = envelope("error");
        response.putString("message", message);
        return response;
    }

    @Override public String getType(Uri uri) { throw new UnsupportedOperationException(); }
    @Override public Cursor query(Uri uri, String[] projection, String selection, String[] args, String sort) {
        throw new UnsupportedOperationException();
    }
    @Override public Uri insert(Uri uri, ContentValues values) { throw new UnsupportedOperationException(); }
    @Override public int update(Uri uri, ContentValues values, String selection, String[] args) {
        throw new UnsupportedOperationException();
    }
    @Override public int delete(Uri uri, String selection, String[] args) { throw new UnsupportedOperationException(); }
}
