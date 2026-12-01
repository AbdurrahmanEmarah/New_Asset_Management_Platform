/**
 * Push devices in the Notifications service. Shape agreed with the Lead for milestone 08
 * (Backend builds it): POST /api/notifications/devices {token, platform}; DELETE /api/notifications/devices/{token}.
 */
import { createHttp, type Fetch, type TokenSource } from './http';

export type DevicePlatform = 'ios' | 'android';

export interface DevicesApi {
  register(device: { token: string; platform: DevicePlatform }): Promise<void>;
  remove(token: string): Promise<void>;
}

export function createDevicesApi(apiUrl: string, getToken: TokenSource, fetchImpl?: Fetch): DevicesApi {
  const request = createHttp(apiUrl, '/api/notifications', getToken, fetchImpl);
  return {
    async register(device) {
      await request('/devices', { method: 'POST', body: JSON.stringify(device) });
    },
    async remove(token) {
      await request(`/devices/${encodeURIComponent(token)}`, { method: 'DELETE' });
    },
  };
}
