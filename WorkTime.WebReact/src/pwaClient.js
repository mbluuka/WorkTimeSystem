// Bridge to the SDK implementation
import {
  createUuid,
  createEvent as sdkCreateEvent,
  getOutbox as sdkGetOutbox,
  syncOutbox as sdkSyncOutbox,
  updateOutboxEvent as sdkUpdateOutboxEvent,
  deleteOutboxEvent as sdkDeleteOutboxEvent,
  clearOutbox as sdkClearOutbox
} from '../../WorkTime.ClientSdk/pwa-client.js';
import { getToken, getCurrentUser } from './api';
export { createUuid };

export async function createEvent(params){
  return sdkCreateEvent(params);
}

export async function getOutbox(){
  const userId = getCurrentUser()?.id;
  return userId ? (await sdkGetOutbox()).filter(event => event.UserId === userId) : [];
}

export async function clearOutbox(ids){
  return sdkClearOutbox(ids);
}

// Корректировка события, которое ещё не ушло на сервер (офлайн-очередь).
export async function updateOutboxEvent(event){
  return sdkUpdateOutboxEvent(event);
}

export async function deleteOutboxEvent(id){
  return sdkDeleteOutboxEvent(id);
}

export async function syncOutbox(opts){
  const token = getToken();
  const userId = getCurrentUser()?.id;
  if (!userId) return { results: [] };
  return sdkSyncOutbox({ ...opts, token, userId });
}
