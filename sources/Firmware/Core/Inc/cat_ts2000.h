/*
 * cat_ts2000.h
 *
 * Author: ENTHRU.NET
 *
 * Modified: 26-11-2026
 *
 * CAT-интерфейс по протоколу Kenwood TS-2000 на единственном USB CDC.
 * Сервисные команды SDR_DEV_APP мультиплексируются в тот же порт
 * с префиксом '@', например "@STAT;", "@SET AMP 1.025;".
 */

#ifndef CAT_TS2000_H_
#define CAT_TS2000_H_

#include "tusb.h"
#include <stdbool.h>
#include <stdint.h>

// TinyUSB CDC instance для CAT + сервисного протокола
#define CAT_CDC_ITF     0

void cat_ts2000_init(void);
void cat_ts2000_task(void);

// Вывод строки в CDC-порт CAT (неблокирующий: ставит кадр в очередь,
// отправка выполняется в cat_ts2000_task())
void cat_write_str(const char *str);

// Сброс очереди передачи (при отключении USB)
void cat_tx_reset(void);

// Принудительно снять CAT-PTT (USB unmount/suspend, таймаут надзора)
void cat_ptt_force_rx(void);

// Режим split: TX работает на частоте VFO B (FB), RX — на VFO A (FA)
extern volatile bool cat_split_enabled;

#endif /* CAT_TS2000_H_ */
