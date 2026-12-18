#include <pthread.h>
#include <stddef.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

// Test doubles for the Rust core C ABI. The typed-contract host tests drive the
// SDK through these: replies and host requests are captured in FIFO queues and
// the host-invoke behaviour is scriptable.

typedef struct Packet {
  uint8_t *bytes;
  size_t count;
  struct Packet *next;
} Packet;
typedef struct {
  Packet *head, *tail;
} Queue;

static pthread_mutex_t lock = PTHREAD_MUTEX_INITIALIZER;
static Queue replies, host_posts, invoke_requests;
static int32_t post_status = 0;
static int32_t invoke_status = 0;
static uint8_t *invoke_reply = NULL;
static size_t invoke_reply_count = 0;
static int32_t invoke_calls = 0;
static int32_t registered = 0;

static void push(Queue *queue, const uint8_t *bytes, size_t count) {
  Packet *packet = malloc(sizeof(Packet));
  packet->bytes = malloc(count ? count : 1);
  memcpy(packet->bytes, bytes, count);
  packet->count = count;
  packet->next = NULL;
  if (queue->tail) queue->tail->next = packet; else queue->head = packet;
  queue->tail = packet;
}
// Copies the oldest packet into `buffer` and returns its length, or -1 when empty.
static intptr_t pop(Queue *queue, uint8_t *buffer, size_t capacity) {
  Packet *packet = queue->head;
  if (!packet) return -1;
  queue->head = packet->next;
  if (!queue->head) queue->tail = NULL;
  intptr_t count = (intptr_t)packet->count;
  if (packet->count <= capacity) memcpy(buffer, packet->bytes, packet->count);
  free(packet->bytes);
  free(packet);
  return count;
}

int32_t dotnative_register_channel(uint32_t id, void (*handler)(const uint8_t *, intptr_t)) {
  pthread_mutex_lock(&lock);
  registered++;
  pthread_mutex_unlock(&lock);
  return 0;
}
int32_t dotnative_plugin_reply(const uint8_t *bytes, intptr_t count) {
  pthread_mutex_lock(&lock);
  push(&replies, bytes, (size_t)count);
  pthread_mutex_unlock(&lock);
  return 0;
}
int32_t dotnative_register_platform_view(const uint8_t *name, size_t name_len,
                                         void *(*create)(uint32_t, void *),
                                         void (*detach)(uint32_t, void *, void *),
                                         void (*rebind)(uint32_t, uint32_t, void *, void *),
                                         void *context) {
  return 0;
}

int32_t dotnative_host_post(const uint8_t *bytes, intptr_t count) {
  pthread_mutex_lock(&lock);
  int32_t status = post_status;
  if (status == 0) push(&host_posts, bytes, (size_t)count);
  pthread_mutex_unlock(&lock);
  return status;
}
int32_t dotnative_host_invoke(const uint8_t *bytes, intptr_t count,
                              void (*reply)(void *, const uint8_t *, intptr_t), void *context) {
  pthread_mutex_lock(&lock);
  invoke_calls++;
  int32_t status = invoke_status;
  uint8_t *canned = NULL;
  size_t canned_count = 0;
  if (status == 0) {
    push(&invoke_requests, bytes, (size_t)count);
    canned_count = invoke_reply_count;
    canned = malloc(canned_count ? canned_count : 1);
    memcpy(canned, invoke_reply, canned_count);
  }
  pthread_mutex_unlock(&lock);
  if (status == 0) {
    reply(context, canned, (intptr_t)canned_count);
    free(canned);
  }
  return status;
}

// Controls used by the tests (declared with @_silgen_name in Swift).
intptr_t stub_take_reply(uint8_t *buffer, size_t capacity) {
  pthread_mutex_lock(&lock);
  intptr_t count = pop(&replies, buffer, capacity);
  pthread_mutex_unlock(&lock);
  return count;
}
intptr_t stub_take_host_post(uint8_t *buffer, size_t capacity) {
  pthread_mutex_lock(&lock);
  intptr_t count = pop(&host_posts, buffer, capacity);
  pthread_mutex_unlock(&lock);
  return count;
}
intptr_t stub_take_invoke_request(uint8_t *buffer, size_t capacity) {
  pthread_mutex_lock(&lock);
  intptr_t count = pop(&invoke_requests, buffer, capacity);
  pthread_mutex_unlock(&lock);
  return count;
}
void stub_set_post_status(int32_t status) {
  pthread_mutex_lock(&lock);
  post_status = status;
  pthread_mutex_unlock(&lock);
}
void stub_set_invoke(int32_t status, const uint8_t *reply, size_t count) {
  pthread_mutex_lock(&lock);
  invoke_status = status;
  free(invoke_reply);
  invoke_reply = malloc(count ? count : 1);
  memcpy(invoke_reply, reply, count);
  invoke_reply_count = count;
  pthread_mutex_unlock(&lock);
}
int32_t stub_invoke_calls(void) {
  pthread_mutex_lock(&lock);
  int32_t calls = invoke_calls;
  pthread_mutex_unlock(&lock);
  return calls;
}
int32_t stub_registered_channels(void) {
  pthread_mutex_lock(&lock);
  int32_t count = registered;
  pthread_mutex_unlock(&lock);
  return count;
}
int32_t stub_host_post_pending(void) {
  pthread_mutex_lock(&lock);
  int32_t pending = host_posts.head != NULL;
  pthread_mutex_unlock(&lock);
  return pending;
}
