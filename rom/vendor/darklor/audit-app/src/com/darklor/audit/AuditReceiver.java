package com.darklor.audit;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

public final class AuditReceiver extends BroadcastReceiver {
    @Override public void onReceive(Context context, Intent intent) {
        try {
            setResultData(AuditCollector.collect(context).toString());
        } catch (Exception e) {
            setResultData("{\"schema_version\":1,\"error\":\"" + e.getClass().getSimpleName() + "\"}");
        }
    }
}
