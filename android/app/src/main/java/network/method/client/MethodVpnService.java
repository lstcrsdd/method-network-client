package network.method.client;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Intent;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.net.VpnService;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.os.PowerManager;
import android.os.SystemClock;
import android.util.Log;

import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * VPN-служба с упором на «неубиваемость»: держит partial wake lock на время
 * соединения (без него QUIC/Hysteria2 не переживает глубокий сон между окнами
 * обслуживания Doze), следит за сменой сети и реальной валидностью VPN-интерфейса
 * (не просто «процесс жив»), сама переподключается и при повторных неудачах —
 * переключается на другой сервер из каталога (тот же принцип авто-fallback,
 * что и в macOS/Windows-клиентах Method).
 */
public final class MethodVpnService extends VpnService {
    private static final String TAG = "MethodVpnService";
    static final String ACTION_START = "network.method.client.START";
    static final String ACTION_STOP = "network.method.client.STOP";
    static final String EXTRA_NAME = "server_name";
    static final String EXTRA_PROTOCOL = "server_protocol";
    static final String EXTRA_SERVER_ID = "server_id";

    // Статус для UI (один процесс → статический слушатель + последнее значение).
    static final int STATUS_DISCONNECTED = 0, STATUS_CONNECTING = 1, STATUS_CONNECTED = 2, STATUS_ERROR = 3;
    interface StatusListener { void onStatus(int status); }
    static volatile StatusListener statusListener;
    static volatile int status = STATUS_DISCONNECTED;
    /** Что показывать на экране. Пишет контур, читает интерфейс. */
    static volatile String currentPath;
    static volatile int aliveAxes;
    static volatile int totalAxes;
    private static volatile long lastProbeAt;
    private static volatile boolean lastProbeOk;

    static boolean activePathVerified() {
        return lastProbeOk && SystemClock.elapsedRealtime() - lastProbeAt < 20_000;
    }
    static volatile String lastReason;
    static volatile long lastReasonAt;

    private static void setStatus(int s) {
        status = s;
        new Handler(Looper.getMainLooper()).post(() -> {
            StatusListener l = statusListener;
            if (l != null) l.onStatus(s);
        });
    }

    private static final int NOTIFICATION_ID = 7001;
    private static final String CHANNEL_ID = "method_vpn";
    private static final long MIN_RECONNECT_INTERVAL_MS = 6_000;
    private static final long HEALTH_CHECK_INTERVAL_MS = 20_000;
    /** Сколько раз подряд считаем «не провалидирован», прежде чем дёргать переподключение —
     * системная валидация VPN-сети иногда просто медленная, не признак реальной проблемы. */
    private static final int UNHEALTHY_CHECKS_BEFORE_RECONNECT = 3;
    private volatile int latestCommand;
    private volatile boolean destroyed;
    private volatile int activeCommand;
    private LibboxRunner libboxRunner;
    private PowerManager.WakeLock wakeLock;
    private ConnectivityManager connectivityManager;
    private volatile ConnectivityManager.NetworkCallback defaultNetworkCallback;
    private volatile ConnectivityManager.NetworkCallback vpnNetworkCallback;
    private final ExecutorService worker = Executors.newSingleThreadExecutor();
    private final Handler mainHandler = new Handler(Looper.getMainLooper());
    private final Runnable retryNetworkChange = () -> triggerReconnect("повторная смена сети");
    private final Runnable healthCheckTick = this::checkHealth;

    private final Object lock = new Object();
    private volatile boolean hasNetwork = true;
    private volatile boolean vpnValidated = true;
    private volatile int unhealthyChecks;
    private volatile long lastReconnectAt;
    private volatile Network vpnNetwork;

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        latestCommand = startId;
        String action = intent != null ? intent.getAction() : null;
        if (ACTION_STOP.equals(action)) {
            worker.execute(() -> {
                synchronized (lock) {
                    if (startId != latestCommand || destroyed) return;
                    fullStopLocked();
                    stopSelfResult(startId);
                }
            });
            return START_NOT_STICKY;
        }

        String serverName = intent != null ? intent.getStringExtra(EXTRA_NAME) : "Method Network";
        String protocol = intent != null ? intent.getStringExtra(EXTRA_PROTOCOL) : "VPN";
        setStatus(STATUS_CONNECTING);
        startForeground(NOTIFICATION_ID, notification(serverName, protocol));
        worker.execute(() -> {
            synchronized (lock) {
                if (startId != latestCommand || destroyed) return;
                activeCommand = startId;
                lastReconnectAt = 0;
                startSingBoxLocked();
            }
        });
        return START_STICKY;
    }

    @Override
    public void onDestroy() {
        destroyed = true;
        synchronized (lock) { fullStopLocked(); }
        worker.shutdown();
        super.onDestroy();
    }

    Builder newBuilder() {
        return new Builder();
    }

    // ───────────── запуск/остановка sing-box ─────────────

    private void startSingBoxLocked() {
        stopVpnLocked();
        try {
            acquireWakeLockLocked();
            if (libboxRunner == null) libboxRunner = new LibboxRunner(this);
            if (!libboxRunner.available()) {
                throw new IllegalStateException("libbox runtime не найден в APK");
            }
            ApiSecret session = new ApiSecret();
            String config = buildLaneConfigLocked(session);
            libboxRunner.start(config);
            if (destroyed || activeCommand != latestCommand) {
                stopVpnLocked();
                return;
            }
            onTunnelUpLocked(session);
        } catch (Throwable error) {
            appendLog("start error: " + error.getClass().getSimpleName());
            stopVpnLocked();
            releaseWakeLockLocked();
            if (!destroyed && activeCommand == latestCommand) {
                setStatus(STATUS_ERROR);
                stopSelfResult(activeCommand);
            }
        }
    }

    /** Управляющий контур. Живёт ровно столько же, сколько туннель. */
    private volatile ApiSecret activeSession;
    private PreferredRoutes preferred;
    private LaneOrchestrator orchestrator;

    /** Счётчик скорости. Тоже живёт ровно столько же, сколько туннель. */
    private TrafficMeter traffic;

    /** Узел, который сейчас несёт трафик. Пусто — ещё не выбран. */
    public static volatile String currentNode;

    /** Байт в секунду вниз и вверх. Читает главный экран. */
    public static volatile long downBps;
    public static volatile long upBps;

    private void startOrchestratorLocked(ApiSecret session) {
        stopOrchestratorLocked();
        try {
            activeSession = session;
            ClashApi api = new ClashApi(session.controller, session.secret);
            orchestrator = new LaneOrchestrator(this, api, preferred, new LaneOrchestrator.Listener() {
                @Override public void onDecision(String text) {
                    if (session != activeSession) return;
                    appendLog(text);
                    lastReason = text;
                    lastReasonAt = System.currentTimeMillis();
                }
                @Override public void onPaths(String path, int alive, int total, boolean currentOk) {
                    if (session != activeSession) return;
                    currentPath = path;
                    aliveAxes = alive;
                    totalAxes = total;
                    lastProbeAt = SystemClock.elapsedRealtime();
                    lastProbeOk = currentOk;
                }
                @Override public void onNode(String routeTag) {
                    if (session != activeSession) return;
                    currentNode = routeTag == null ? null : routeTitles.get(routeTag);
                }
            });
            orchestrator.start();

            traffic = new TrafficMeter((down, up) -> {
                if (session != activeSession) return;
                downBps = down;
                upBps = up;
            });
            traffic.start();
        } catch (Throwable t) {
            // Без контура туннель всё равно работает: внутри оси живого держит
            // само ядро. Теряется верхний ярус — выбор СПОСОБА пройти, — и об
            // этом надо сказать, а не молчать.
            appendLog("контур выбора не запустился: " + t);
        }
    }

    private void stopOrchestratorLocked() {
        activeSession = null;
        lastProbeOk = false;
        lastReason = null;
        lastReasonAt = 0;
        currentPath = null;
        currentNode = null;
        aliveAxes = 0;
        totalAxes = 0;
        downBps = 0;
        upBps = 0;
        if (traffic != null) {
            traffic.stop();
            traffic = null;
        }
        if (orchestrator != null) {
            orchestrator.stop();
            orchestrator = null;
        }
    }

    private void onTunnelUpLocked(ApiSecret session) {
        startOrchestratorLocked(session);
        unhealthyChecks = 0;
        registerNetworkCallbacksLocked();
        setStatus(STATUS_CONNECTED);
        scheduleHealthCheck();
    }

    private void stopVpnLocked() {
        unregisterNetworkCallbacksLocked();
        mainHandler.removeCallbacks(retryNetworkChange);
        mainHandler.removeCallbacks(healthCheckTick);
        stopOrchestratorLocked();
        if (libboxRunner != null) libboxRunner.stop();
    }

    private void fullStopLocked() {
        stopVpnLocked();
        releaseWakeLockLocked();
        if (status != STATUS_ERROR) setStatus(STATUS_DISCONNECTED);
    }

    // ───────────── WakeLock — без него туннель не переживает глубокий сон ─────────────

    private void acquireWakeLockLocked() {
        if (wakeLock != null && wakeLock.isHeld()) return;
        PowerManager pm = (PowerManager) getSystemService(POWER_SERVICE);
        if (pm == null) return;
        wakeLock = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "network.method.vpn:tunnel");
        wakeLock.setReferenceCounted(false);
        wakeLock.acquire();
    }

    private void releaseWakeLockLocked() {
        if (wakeLock != null && wakeLock.isHeld()) wakeLock.release();
        wakeLock = null;
    }

    // ───────────── сеть: реакция на смену сети + реальная валидность туннеля ─────────────

    private void registerNetworkCallbacksLocked() {
        if (connectivityManager == null) {
            connectivityManager = (ConnectivityManager) getSystemService(CONNECTIVITY_SERVICE);
        }
        if (connectivityManager == null) return;
        unregisterNetworkCallbacksLocked();

        hasNetwork = true;
        defaultNetworkCallback = new ConnectivityManager.NetworkCallback() {
            @Override public void onLost(Network network) {
                if (this != defaultNetworkCallback) return;
                hasNetwork = false;
            }
            @Override public void onAvailable(Network network) {
                if (this != defaultNetworkCallback) return;
                boolean wasLost = !hasNetwork;
                hasNetwork = true;
                if (wasLost) triggerReconnect("сеть восстановлена после потери");
            }
        };
        try {
            connectivityManager.registerDefaultNetworkCallback(defaultNetworkCallback, mainHandler);
        } catch (Throwable e) {
            appendLog("registerDefaultNetworkCallback failed: " + e);
        }

        vpnValidated = true;
        unhealthyChecks = 0;
        vpnNetworkCallback = new ConnectivityManager.NetworkCallback() {
            @Override public void onCapabilitiesChanged(Network network, NetworkCapabilities caps) {
                if (this != vpnNetworkCallback) return;
                vpnNetwork = network;
                vpnValidated = caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED);
            }
            @Override public void onLost(Network network) {
                if (this == vpnNetworkCallback && network.equals(vpnNetwork)) triggerReconnect("VPN-сеть пропала");
            }
        };
        try {
            NetworkRequest request = new NetworkRequest.Builder()
                    .addTransportType(NetworkCapabilities.TRANSPORT_VPN)
                    .removeCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
                    .build();
            connectivityManager.registerNetworkCallback(request, vpnNetworkCallback, mainHandler);
        } catch (Throwable e) {
            appendLog("registerNetworkCallback(VPN) failed: " + e);
        }
    }

    private void unregisterNetworkCallbacksLocked() {
        if (connectivityManager == null) return;
        if (defaultNetworkCallback != null) {
            try { connectivityManager.unregisterNetworkCallback(defaultNetworkCallback); } catch (Throwable ignored) { }
            defaultNetworkCallback = null;
        }
        if (vpnNetworkCallback != null) {
            try { connectivityManager.unregisterNetworkCallback(vpnNetworkCallback); } catch (Throwable ignored) { }
            vpnNetworkCallback = null;
        }
        vpnNetwork = null;
    }

    private void scheduleHealthCheck() {
        mainHandler.removeCallbacks(healthCheckTick);
        mainHandler.postDelayed(healthCheckTick, HEALTH_CHECK_INTERVAL_MS);
    }

    /** Периодическая проверка: несколько раз подряд без валидации — реальная проблема. */
    private void checkHealth() {
        if (status != STATUS_CONNECTED) return;
        if (vpnValidated) {
            unhealthyChecks = 0;
        } else {
            unhealthyChecks++;
            if (unhealthyChecks >= UNHEALTHY_CHECKS_BEFORE_RECONNECT) {
                unhealthyChecks = 0;
                triggerReconnect("VPN-сеть невалидна " + UNHEALTHY_CHECKS_BEFORE_RECONNECT + " проверки подряд");
                return;
            }
        }
        scheduleHealthCheck();
    }

    // ───────────── переподключение / авто-переключение сервера ─────────────

    // Все события сети и таймер приходят на mainHandler. Старое событие
    // не должно поднять VPN после «Отключить» или перезапустить новую сессию.
    private void triggerReconnect(String reason) {
        if (destroyed || status != STATUS_CONNECTED || activeCommand != latestCommand) return;
        int command = latestCommand;
        long now = SystemClock.elapsedRealtime();
        if (lastReconnectAt != 0 && now - lastReconnectAt < MIN_RECONNECT_INTERVAL_MS) {
            mainHandler.removeCallbacks(retryNetworkChange);
            mainHandler.postDelayed(retryNetworkChange, MIN_RECONNECT_INTERVAL_MS - (now - lastReconnectAt));
            return;
        }
        lastReconnectAt = now;
        setStatus(STATUS_CONNECTING);
        worker.execute(() -> {
            synchronized (lock) {
                if (destroyed || command != latestCommand || command != activeCommand) return;
                appendLog("reconnect: " + reason);
                startSingBoxLocked();
            }
        });
    }

    /** Базовый план из Rust. Проверяем локальный API перед передачей в libbox. */
    private String buildLaneConfigLocked(ApiSecret session) throws Exception {
        if (!MethodCore.isAvailable()) {
            throw new IllegalStateException("общий слой недоступен: библиотека не загрузилась");
        }
        Store store = new Store(this);
        if (store.profileCount() == 0) {
            throw new IllegalStateException("серверов нет: добавьте ссылку или подписку");
        }
        String selected = store.selectedProfileKey();
        String profiles = store.connectionProfilesJson(selected);
        // Стек TUN назначает КЛИЕНТ, а не общий слой: разница платформенная.
        // `system` разбирает пакеты средствами ядра ОС и быстрее, но требует
        // системных прав — на macOS их даёт привилегированный демон. На Android
        // приложению перехватывать TCP не дают, поэтому нужен `gvisor`,
        // разбирающий пакеты внутри процесса.
        //
        // Ошибка здесь не похожа на ошибку: с `system` туннель поднимается,
        // рисует «Защищено», UDP частично ходит и DNS-запросы видны в журнале,
        // а TCP не доходит до ядра ВОВСЕ — ни строки о соединении. Читается как
        // «узлы не отвечают». Стоило часа поисков на живом телефоне 2026-08-24.
        String options = new org.json.JSONObject()
                .put("clashSecret", session.secret)
                .put("clashController", session.controller)
                .put("tunStack", "gvisor").toString();
        // Политику берём пользовательскую: без неё сценарии человека просто не
        // доедут до ядра, а он будет видеть их в списке и считать, что они
        // работают.
        String policy = new PolicyStore(this).json();
        String plan = MethodCore.buildLanes(profiles, policy.isEmpty() ? null : policy, options);
        org.json.JSONObject planJson = new org.json.JSONObject(plan);
        rememberRoutes(planJson.optJSONObject("routes"));
        org.json.JSONObject config = planJson.getJSONObject("config");
        preferred = new PreferredRoutes();
        preferred.configure(config.getJSONArray("outbounds"), !selected.isEmpty());
        org.json.JSONArray inputs = config.getJSONArray("inbounds");
        org.json.JSONObject api = config.getJSONObject("experimental").getJSONObject("clash_api");
        if (inputs.length() != 1 || !"tun".equals(inputs.getJSONObject(0).getString("type"))
                || !session.controller.equals(api.getString("external_controller"))
                || !session.secret.equals(api.getString("secret"))) {
            throw new IllegalStateException("неверная конфигурация локального API");
        }
        return config.toString();
    }

    /**
     * Тег маршрута → как назвать узел человеку.
     *
     * <p>Ядро на вопрос «что сейчас несёт трафик» отвечает тегом вида «R6» —
     * внутренним именем, которое человеку не говорит ничего. Соответствие
     * тегов профилям знает общий слой; здесь мы его просто запоминаем в момент
     * сборки конфига, чтобы потом было чем подписать выбранный путь.
     */
    static volatile java.util.Map<String, String> routeTitles = new java.util.HashMap<>();

    private void rememberRoutes(org.json.JSONObject routes) {
        java.util.Map<String, String> out = new java.util.HashMap<>();
        if (routes != null) {
            for (java.util.Iterator<String> it = routes.keys(); it.hasNext(); ) {
                String tag = it.next();
                org.json.JSONObject p = routes.optJSONObject(tag);
                if (p == null) continue;
                out.put(tag, p.optString("name") + " · " + p.optString("host")
                        + ":" + p.optInt("port"));
            }
        }
        routeTitles = out;
    }

    private synchronized void appendLog(String line) {
        Log.i(TAG, line);
        try {
            java.io.File dir = new java.io.File(getFilesDir(), "logs");
            dir.mkdirs();
            java.io.File log = new java.io.File(dir, "method-vpn.log");
            try (java.io.FileWriter writer = new java.io.FileWriter(log, log.length() < 512 * 1024)) {
                writer.write(System.currentTimeMillis() + " " + line + "\n");
            }
        } catch (java.io.IOException ignored) {
        }
    }

    private Notification notification(String serverName, String protocol) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            NotificationChannel channel = new NotificationChannel(
                    CHANNEL_ID,
                    "Method VPN",
                    NotificationManager.IMPORTANCE_LOW
            );
            NotificationManager manager = getSystemService(NotificationManager.class);
            if (manager != null) manager.createNotificationChannel(channel);
        }

        Intent open = new Intent(this, MainActivity.class);
        PendingIntent pending = PendingIntent.getActivity(
                this,
                0,
                open,
                Build.VERSION.SDK_INT >= Build.VERSION_CODES.M ? PendingIntent.FLAG_IMMUTABLE : 0
        );

        Notification.Builder builder = Build.VERSION.SDK_INT >= Build.VERSION_CODES.O
                ? new Notification.Builder(this, CHANNEL_ID)
                : new Notification.Builder(this);

        return builder
                .setSmallIcon(R.drawable.ic_stat_method)
                .setContentTitle("Method Network")
                .setContentText(serverName + " · " + protocol)
                .setContentIntent(pending)
                .setOngoing(true)
                .build();
    }
}
