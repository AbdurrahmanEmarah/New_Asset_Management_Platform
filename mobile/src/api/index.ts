/**
 * Sample APIs for demo mode ("Use sample data", development only).
 * Signed in for real, the APIs come from useAuth() instead.
 */
import { MockAssetsApi } from './mockAssets';
import { MockInventoryApi } from './mockInventory';
import { MockWorkOrdersApi } from './mockWorkOrders';

export * from './types';

export const demoWorkOrders = new MockWorkOrdersApi();
export const demoAssets = new MockAssetsApi();
export const demoInventory = new MockInventoryApi();

/** Demo-only switch: pretend the phone has no signal. */
export const demoNetwork = {
  isOnline: () => demoWorkOrders.isOnline(),
  setOnline: (online: boolean) => {
    demoWorkOrders.setOnline(online);
    demoAssets.online = online;
    demoInventory.online = online;
  },
};
