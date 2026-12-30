package com.popskya.popin;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.graphics.drawable.Icon;
import android.os.IBinder;

/** Runs while a PC is open. Without it Android cuts the app's internet as soon as another app is in front, even the one that picks a file. Its notification says so and can disconnect. */
public final class StayOn extends Service {
    private static final String LEAVE = "leave";
    @Override public IBinder onBind(Intent i) { return null; }
    @Override public int onStartCommand(Intent i, int flags, int id) {
        if (i != null && LEAVE.equals(i.getAction())) { MainActivity.disconnect(); return START_NOT_STICKY; }
        NotificationManager all = getSystemService(NotificationManager.class);
        all.createNotificationChannel(new NotificationChannel("connected", "Connected to a PC", NotificationManager.IMPORTANCE_LOW));
        PendingIntent open = PendingIntent.getActivity(this, 0, new Intent(this, MainActivity.class), PendingIntent.FLAG_IMMUTABLE);
        PendingIntent leave = PendingIntent.getService(this, 1, new Intent(this, StayOn.class).setAction(LEAVE), PendingIntent.FLAG_IMMUTABLE);
        Notification n = new Notification.Builder(this, "connected").setSmallIcon(R.drawable.small).setColor(0xFF12B98A).setContentTitle("Connected to your PC")
            .setContentText("Stays on until you disconnect, or 20 minutes without use.").setContentIntent(open).setOngoing(true)
            .addAction(new Notification.Action.Builder(Icon.createWithResource(this, R.drawable.small), "Disconnect", leave).build()).build();
        try { startForeground(1, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE); } catch (RuntimeException e) { stopSelf(); } // not allowed right now: the page then gets back by itself after a drop
        return START_NOT_STICKY;
    }
}
