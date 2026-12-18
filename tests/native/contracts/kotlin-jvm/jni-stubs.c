// JNI test doubles for the Rust core bridge (NativeChannels.nativeReply & co) and the
// controls used by kotlin-glue-test.kt. Build: cc -shared -fPIC -I$JAVA_HOME/include ...
#include <jni.h>
#include <pthread.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

typedef struct Packet {
  jbyte *bytes;
  jsize count;
  struct Packet *next;
} Packet;
typedef struct {
  Packet *head, *tail;
} Queue;

static pthread_mutex_t lock = PTHREAD_MUTEX_INITIALIZER;
static Queue replies, host_posts, invoke_requests;
static jint post_status = 0;
static jint invoke_mode = 0; // 0 reply with canned bytes, 1 no host (null), 3 timeout (one byte)
static jbyte *invoke_reply = NULL;
static jsize invoke_reply_count = 0;
static jint invoke_calls = 0;

static void push(Queue *queue, JNIEnv *env, jbyteArray array) {
  Packet *packet = malloc(sizeof(Packet));
  packet->count = (*env)->GetArrayLength(env, array);
  packet->bytes = malloc(packet->count ? packet->count : 1);
  (*env)->GetByteArrayRegion(env, array, 0, packet->count, packet->bytes);
  packet->next = NULL;
  if (queue->tail) queue->tail->next = packet; else queue->head = packet;
  queue->tail = packet;
}
static jbyteArray pop(Queue *queue, JNIEnv *env) {
  Packet *packet = queue->head;
  if (!packet) return NULL;
  queue->head = packet->next;
  if (!queue->head) queue->tail = NULL;
  jbyteArray array = (*env)->NewByteArray(env, packet->count);
  (*env)->SetByteArrayRegion(env, array, 0, packet->count, packet->bytes);
  free(packet->bytes);
  free(packet);
  return array;
}

JNIEXPORT jint JNICALL Java_com_dotnative_plugins_NativeChannels_registerNative(JNIEnv *env, jclass cls, jint id) {
  return 0;
}
JNIEXPORT jint JNICALL Java_com_dotnative_plugins_NativeChannels_nativeReply(JNIEnv *env, jclass cls, jbyteArray bytes) {
  pthread_mutex_lock(&lock);
  push(&replies, env, bytes);
  pthread_mutex_unlock(&lock);
  return 0;
}
JNIEXPORT jint JNICALL Java_com_dotnative_plugins_NativeChannels_nativeHostPost(JNIEnv *env, jclass cls, jbyteArray bytes) {
  pthread_mutex_lock(&lock);
  jint status = post_status;
  if (status == 0) push(&host_posts, env, bytes);
  pthread_mutex_unlock(&lock);
  return status;
}
JNIEXPORT jbyteArray JNICALL Java_com_dotnative_plugins_NativeChannels_nativeHostInvoke(JNIEnv *env, jclass cls, jbyteArray bytes) {
  pthread_mutex_lock(&lock);
  invoke_calls++;
  jint mode = invoke_mode;
  jbyteArray result = NULL;
  if (mode == 0) {
    push(&invoke_requests, env, bytes);
    result = (*env)->NewByteArray(env, invoke_reply_count);
    (*env)->SetByteArrayRegion(env, result, 0, invoke_reply_count, invoke_reply);
  } else if (mode == 3) {
    jbyte status = 3;
    result = (*env)->NewByteArray(env, 1);
    (*env)->SetByteArrayRegion(env, result, 0, 1, &status);
  }
  pthread_mutex_unlock(&lock);
  return result;
}

JNIEXPORT jbyteArray JNICALL Java_com_dotnative_contractsample_test_Stubs_takeReply(JNIEnv *env, jclass cls) {
  pthread_mutex_lock(&lock);
  jbyteArray result = pop(&replies, env);
  pthread_mutex_unlock(&lock);
  return result;
}
JNIEXPORT jbyteArray JNICALL Java_com_dotnative_contractsample_test_Stubs_takeHostPost(JNIEnv *env, jclass cls) {
  pthread_mutex_lock(&lock);
  jbyteArray result = pop(&host_posts, env);
  pthread_mutex_unlock(&lock);
  return result;
}
JNIEXPORT jbyteArray JNICALL Java_com_dotnative_contractsample_test_Stubs_takeInvokeRequest(JNIEnv *env, jclass cls) {
  pthread_mutex_lock(&lock);
  jbyteArray result = pop(&invoke_requests, env);
  pthread_mutex_unlock(&lock);
  return result;
}
JNIEXPORT void JNICALL Java_com_dotnative_contractsample_test_Stubs_setPostStatus(JNIEnv *env, jclass cls, jint status) {
  pthread_mutex_lock(&lock);
  post_status = status;
  pthread_mutex_unlock(&lock);
}
JNIEXPORT void JNICALL Java_com_dotnative_contractsample_test_Stubs_setInvoke(JNIEnv *env, jclass cls, jint mode, jbyteArray reply) {
  pthread_mutex_lock(&lock);
  invoke_mode = mode;
  free(invoke_reply);
  invoke_reply_count = (*env)->GetArrayLength(env, reply);
  invoke_reply = malloc(invoke_reply_count ? invoke_reply_count : 1);
  (*env)->GetByteArrayRegion(env, reply, 0, invoke_reply_count, invoke_reply);
  pthread_mutex_unlock(&lock);
}
JNIEXPORT jint JNICALL Java_com_dotnative_contractsample_test_Stubs_invokeCalls(JNIEnv *env, jclass cls) {
  pthread_mutex_lock(&lock);
  jint calls = invoke_calls;
  pthread_mutex_unlock(&lock);
  return calls;
}
