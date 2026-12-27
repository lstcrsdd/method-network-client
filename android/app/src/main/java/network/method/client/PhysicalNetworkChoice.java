package network.method.client;

import java.util.HashMap;
import java.util.Map;

/** Одноразовый снимок. Смена сети не должна зависеть от порядка интерфейсов в Linux. */
final class PhysicalNetworkChoice {
    private final Map<String, Integer> priorities = new HashMap<>();

    void add(String name, boolean vpn, boolean internet, boolean active,
             boolean validated, boolean underlyingTransport) {
        if (!eligible(name)) return;
        if (vpn || !internet) {
            priorities.putIfAbsent(name, -1);
            return;
        }
        // Выбор Android важнее эвристик, в том числе в сетях с отключёнными
        // проверками интернета. Если сеть по умолчанию — VPN, ищем физическую.
        int priority = active ? 16 : 2 + (validated ? 8 : 0) + (underlyingTransport ? 4 : 0);
        priorities.merge(name, priority, Math::max);
    }

    static boolean eligible(String name) {
        return name != null && !name.isEmpty() && !name.startsWith("tun") && !name.startsWith("lo");
    }

    int priority(String name) {
        if (!eligible(name)) return -1;
        // На некоторых прошивках список сетей пуст. Сохраняем прежний
        // порядок только как запасной вариант при одинаковых данных ОС.
        int base = priorities.getOrDefault(name, 0);
        return base < 0 ? -1 : base + (name.startsWith("wlan") ? 1 : 0);
    }
}
