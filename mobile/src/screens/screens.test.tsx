import AsyncStorage from '@react-native-async-storage/async-storage';
import { fireEvent, screen, waitFor } from '@testing-library/react-native';
import * as WebBrowser from 'expo-web-browser';
import { RefusedError } from '@/api/http';
import { ApiError } from '@/api/types';
import { loadMyJobs } from '@/jobs/repository';
import { createSender } from '@/offline/send';
import { resetTestApi, testApi } from '@/test-api';
import { renderScreen } from '@/test-utils';
import { AssetScreen } from './AssetScreen';
import { CompleteJobScreen } from './CompleteJobScreen';
import { JobDetailScreen } from './JobDetailScreen';
import { MyJobsScreen } from './MyJobsScreen';
import { PartScreen } from './PartScreen';
import { ScanScreen } from './ScanScreen';

let mockCanReport = true;
jest.mock('@/auth/AuthProvider', () => {
  const { testApi: holder } = jest.requireActual('@/test-api');
  return {
    useAuth: () => ({
      session: { status: 'signed-in', demo: false },
      assets: holder.assets,
      workorders: holder.current,
      inventory: holder.inventory,
      canReportFaults: mockCanReport,
    }),
  };
});

let mockShot: { canceled: boolean; assets: { uri: string; mimeType: string; fileSize: number }[] } = { canceled: true, assets: [] };
jest.mock('expo-image-picker', () => ({
  requestCameraPermissionsAsync: async () => ({ granted: true, canAskAgain: true }),
  launchCameraAsync: async () => mockShot,
}));
jest.mock('expo-web-browser', () => ({ openBrowserAsync: jest.fn(async () => ({ type: 'opened' })) }));

const mockRouter = { push: jest.fn(), navigate: jest.fn(), back: jest.fn(), replace: jest.fn(), dismissTo: jest.fn(), canGoBack: () => true };
let mockParams: Record<string, string> = {};
jest.mock('expo-router', () => ({
  useRouter: () => mockRouter,
  useLocalSearchParams: () => mockParams,
  useFocusEffect: () => undefined,
  useIsFocused: () => true,
}));

let mockPermission: { granted: boolean; canAskAgain: boolean } | null = { granted: true, canAskAgain: true };
jest.mock('expo-camera', () => {
  const { View } = jest.requireActual('react-native');
  return {
    CameraView: (props: object) => <View {...props} />,
    useCameraPermissions: () => [mockPermission, jest.fn()],
  };
});

beforeEach(async () => {
  await AsyncStorage.clear();
  resetTestApi();
  jest.clearAllMocks();
  mockParams = {};
  mockPermission = { granted: true, canAskAgain: true };
  mockShot = { canceled: true, assets: [] };
  mockCanReport = true;
});

const send = () => createSender({ workorders: testApi.current, assets: testApi.assets, inventory: testApi.inventory });

describe('My jobs', () => {
  it('shows loading while the jobs are on their way', async () => {
    jest.spyOn(testApi.current, 'listMine').mockReturnValueOnce(new Promise(() => {}));
    await renderScreen(<MyJobsScreen />);
    expect(screen.getByText('Loading your jobs…')).toBeOnTheScreen();
  });

  it('shows my open jobs from the Work Orders API', async () => {
    await renderScreen(<MyJobsScreen />);
    expect(await screen.findByText('Condenser fan 2 vibration high')).toBeOnTheScreen();
    expect(screen.getByText('Fire pump FP-1 fails to start on test')).toBeOnTheScreen();
    expect(screen.getByText('WO-000102')).toBeOnTheScreen();
  });

  it('filters to overdue jobs', async () => {
    const spy = jest.spyOn(testApi.current, 'listMine');
    await renderScreen(<MyJobsScreen />);
    await screen.findByText('Condenser fan 2 vibration high');
    await fireEvent.press(screen.getByRole('tab', { name: 'Overdue jobs' }));
    await waitFor(() => expect(screen.queryByText('Condenser fan 2 vibration high')).toBeNull());
    expect(screen.getByText('Fire pump FP-1 fails to start on test')).toBeOnTheScreen();
    expect(spy).toHaveBeenLastCalledWith('overdue');
  });

  it('shows the error with Try again', async () => {
    const spy = jest.spyOn(testApi.current, 'listMine').mockRejectedValueOnce(new ApiError('The server is down for maintenance.'));
    await renderScreen(<MyJobsScreen />);
    expect(await screen.findByText('The server is down for maintenance.')).toBeOnTheScreen();
    await fireEvent.press(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('Condenser fan 2 vibration high')).toBeOnTheScreen();
    expect(spy).toHaveBeenCalledTimes(2);
  });

  it('says what to do when there are no jobs', async () => {
    jest.spyOn(testApi.current, 'listMine').mockResolvedValueOnce([]);
    await renderScreen(<MyJobsScreen />);
    expect(await screen.findByText('No jobs for you right now')).toBeOnTheScreen();
  });

  it('shows the jobs saved on the phone when there is no signal', async () => {
    await loadMyJobs(testApi.current, 'open'); // an earlier visit with signal saved a copy
    testApi.current.setOnline(false);
    await renderScreen(<MyJobsScreen />);
    expect(await screen.findByText(/No connection. Showing the jobs saved on this phone/)).toBeOnTheScreen();
    expect(screen.getByText('Condenser fan 2 vibration high')).toBeOnTheScreen();
  });
});

describe('Job detail', () => {
  beforeEach(() => {
    mockParams = { id: 'wo-2' };
  });

  it('shows the header with a link to the asset, and only the moves that make sense', async () => {
    await renderScreen(<JobDetailScreen />);
    expect(await screen.findByText('Condenser fan 2 vibration high')).toBeOnTheScreen();
    expect(screen.getByText('WO-000102')).toBeOnTheScreen();
    expect(screen.getByLabelText('High priority')).toBeOnTheScreen();
    await fireEvent.press(screen.getByRole('link', { name: 'Open asset INV-00417: Chiller CH-2' }));
    expect(mockRouter.push).toHaveBeenCalledWith('/asset/a-417');

    expect(screen.getByRole('button', { name: 'Start job' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: 'Put on hold' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Complete job' })).toBeDisabled();
    expect(screen.getByText('Start the job before completing it.')).toBeOnTheScreen();
    expect(screen.getByRole('checkbox', { name: 'Isolate power and lock out' })).toBeDisabled();
  });

  it('starts, ticks steps (a reading where there is a unit) and then allows Complete', async () => {
    await renderScreen(<JobDetailScreen />);
    await fireEvent.press(await screen.findByRole('button', { name: 'Start job' }));
    await waitFor(() => expect(screen.getByLabelText('In progress')).toBeOnTheScreen());

    await fireEvent.press(screen.getByRole('checkbox', { name: 'Isolate power and lock out' }));
    await fireEvent.press(screen.getByRole('checkbox', { name: 'Inspect fan 2 mounts and blades' }));

    const measure = screen.getByRole('checkbox', { name: 'Measure vibration after the fix' });
    expect(measure).toBeDisabled();
    expect(screen.getByText('Enter the reading in mm/s first.')).toBeOnTheScreen();
    await fireEvent.changeText(screen.getByLabelText('Measure vibration after the fix reading (mm/s)'), '3,2');
    await fireEvent.press(screen.getByRole('checkbox', { name: 'Measure vibration after the fix' }));
    await fireEvent.press(screen.getByRole('checkbox', { name: 'Restore power and run for 10 minutes' }));

    await waitFor(() => expect(screen.getByRole('button', { name: 'Complete job' })).toBeEnabled());
    await waitFor(async () => {
      const server = await testApi.current.get('wo-2');
      expect(server?.checklist.find((s) => s.id === 'c3')).toMatchObject({ done: true, reading: 3.2 });
    });
  });

  it('puts a job on hold with a reason', async () => {
    testApi.current.officeSets('wo-2', { status: 'in_progress' });
    await renderScreen(<JobDetailScreen />);
    await fireEvent.press(await screen.findByRole('button', { name: 'Put on hold' }));
    expect(screen.getByRole('button', { name: 'Put on hold' })).toBeDisabled();
    expect(screen.getByText('Say why the job is on hold, so the planner knows what it is waiting for.')).toBeOnTheScreen();
    await fireEvent.changeText(screen.getByLabelText('Hold reason'), 'Waiting for a motor mount');
    await fireEvent.press(screen.getByRole('button', { name: 'Put on hold' }));
    expect(await screen.findByText('On hold: Waiting for a motor mount')).toBeOnTheScreen();
    expect(screen.getByRole('button', { name: 'Resume job' })).toBeEnabled();
    await waitFor(async () => expect((await testApi.current.get('wo-2'))?.holdReason).toBe('Waiting for a motor mount'));
  });

  it('adds a note and logs labour', async () => {
    await renderScreen(<JobDetailScreen />);
    await screen.findByText('Condenser fan 2 vibration high');
    expect(screen.getByRole('button', { name: 'Add note' })).toBeDisabled();
    await fireEvent.changeText(screen.getByLabelText('New note'), 'Blade 3 cracked');
    await fireEvent.press(screen.getByRole('button', { name: 'Add note' }));
    expect(await screen.findByText('Blade 3 cracked')).toBeOnTheScreen();

    await fireEvent.changeText(screen.getByLabelText('Minutes worked'), '1.5');
    expect(screen.getByText('Enter minutes as a whole number, like 30.')).toBeOnTheScreen();
    await fireEvent.changeText(screen.getByLabelText('Minutes worked'), '90');
    await fireEvent.press(screen.getByRole('button', { name: 'Log time' }));
    expect(await screen.findByText('1 h 30 min')).toBeOnTheScreen();
    await waitFor(async () => expect((await testApi.current.get('wo-2'))?.labourMinutes).toBe(90));
  });

  it('queues changes without signal and sends them in order when back online', async () => {
    const { queue } = await renderScreen(<JobDetailScreen />);
    await screen.findByText('Condenser fan 2 vibration high');
    testApi.current.setOnline(false);

    await fireEvent.press(screen.getByRole('button', { name: 'Start job' }));
    await fireEvent.press(await screen.findByRole('checkbox', { name: 'Isolate power and lock out' }));
    expect(await screen.findByText(/Offline: 2 changes saved on this phone/)).toBeOnTheScreen();
    expect(screen.getByRole('checkbox', { name: 'Isolate power and lock out' })).toBeChecked();

    testApi.current.setOnline(true);
    await queue.flush(send());
    await waitFor(() => expect(screen.queryByText(/Offline:/)).toBeNull());
    const server = await testApi.current.get('wo-2');
    expect(server?.status).toBe('in_progress');
    expect(server?.checklist[0]?.done).toBe(true);
  });

  it('asks the technician to review when someone else changed the job (409), instead of retrying', async () => {
    const { queue } = await renderScreen(<JobDetailScreen />);
    await screen.findByText('Condenser fan 2 vibration high');
    testApi.current.setOnline(false);
    await fireEvent.press(screen.getByRole('button', { name: 'Start job' }));
    await fireEvent.press(await screen.findByRole('checkbox', { name: 'Isolate power and lock out' }));

    // Meanwhile the planner cancels the job.
    testApi.current.officeSets('wo-2', { status: 'cancelled' });
    testApi.current.setOnline(true);
    const sendSpy = jest.spyOn(testApi.current, 'send');
    await queue.flush(send());

    expect(await screen.findByText('Review this job')).toBeOnTheScreen();
    // The sentence shows in the banner (with Review) and in the job's review panel.
    expect(screen.getAllByText('This job is finished.')).toHaveLength(2);
    expect(screen.getByRole('button', { name: 'Review WO-000102' })).toBeOnTheScreen();
    expect(screen.getByText(/1 later change is waiting behind it/)).toBeOnTheScreen();
    expect(sendSpy).toHaveBeenCalledTimes(1); // the tick was held back, not sent blindly
    expect(screen.getByLabelText('Cancelled')).toBeOnTheScreen();

    await fireEvent.press(screen.getAllByRole('button', { name: 'Discard' })[0]!);
    await waitFor(() => expect(screen.queryAllByText('This job is finished.')).toHaveLength(0));
  });

  it('shows a refused reading under its step', async () => {
    testApi.current.officeSets('wo-2', { status: 'in_progress' });
    jest
      .spyOn(testApi.current, 'send')
      .mockRejectedValueOnce(new RefusedError('Enter a reading between 0 and 50 mm/s.', 400));
    await renderScreen(<JobDetailScreen />);
    await fireEvent.changeText(await screen.findByLabelText('Measure vibration after the fix reading (mm/s)'), '900');
    await fireEvent.press(screen.getByRole('checkbox', { name: 'Measure vibration after the fix' }));
    expect(await screen.findAllByText('Enter a reading between 0 and 50 mm/s.')).not.toHaveLength(0);
  });

  it('keeps a job photo on the phone and uploads it to the job’s asset', async () => {
    mockShot = { canceled: false, assets: [{ uri: 'blob:photo', mimeType: 'image/jpeg', fileSize: 1_000_000 }] };
    const upload = jest.spyOn(testApi.assets, 'uploadDocument');
    await renderScreen(<JobDetailScreen />);
    await fireEvent.press(await screen.findByRole('button', { name: 'Add a photo' }));
    await waitFor(() => expect(upload).toHaveBeenCalledWith('a-417', expect.objectContaining({ type: 'image/jpeg' })));
  });
});

describe('Complete job', () => {
  it('completes a job whose checklist is done, with a note', async () => {
    mockParams = { id: 'wo-2' };
    const api = testApi.current;
    await api.send({ kind: 'wo.start', workOrderId: 'wo-2', number: 'WO-000102' });
    for (const itemId of ['c1', 'c2', 'c4']) await api.send({ kind: 'wo.tick', workOrderId: 'wo-2', number: 'WO-000102', itemId, done: true, reading: null });
    await api.send({ kind: 'wo.tick', workOrderId: 'wo-2', number: 'WO-000102', itemId: 'c3', done: true, reading: 2.4 });
    const sendSpy = jest.spyOn(api, 'send');

    await renderScreen(<CompleteJobScreen />);
    expect(await screen.findByText('Measure vibration after the fix: 2.4 mm/s')).toBeOnTheScreen();
    await fireEvent.changeText(screen.getByLabelText('Completion note'), 'Replaced the mount');
    await fireEvent.press(screen.getByRole('button', { name: 'Complete job' }));

    expect(await screen.findByText('Job completed')).toBeOnTheScreen();
    await waitFor(() => expect(sendSpy).toHaveBeenCalledWith(expect.objectContaining({ kind: 'wo.complete', note: 'Replaced the mount' })));
  });

  it('shows why a job cannot be completed yet', async () => {
    mockParams = { id: 'wo-1' };
    await renderScreen(<CompleteJobScreen />);
    expect(await screen.findByText('Finish the checklist first: 2 of 3 steps are not done.')).toBeOnTheScreen();
    expect(screen.getByRole('button', { name: 'Complete job' })).toBeDisabled();
  });
});

describe('Report a fault', () => {
  beforeEach(() => {
    mockParams = { id: 'a-417' };
  });

  it('raises a request on the asset', async () => {
    const raise = jest.spyOn(testApi.current, 'raise');
    await renderScreen(<AssetScreen />);
    await fireEvent.press(await screen.findByRole('button', { name: 'Report a fault' }));
    expect(screen.getByRole('button', { name: 'Send report' })).toBeDisabled();
    await fireEvent.changeText(screen.getByLabelText('What is wrong'), 'Fan rattles at full speed');
    await fireEvent.press(screen.getByRole('radio', { name: 'Urgent' }));
    await fireEvent.press(screen.getByRole('button', { name: 'Send report' }));

    expect(await screen.findByText(/Reported as WO-000201/)).toBeOnTheScreen();
    expect(raise).toHaveBeenCalledWith({ assetId: 'a-417', title: 'Fan rattles at full speed', description: '', priority: 'urgent' });
  });

  it('shows "still being loaded" as written, with Try again', async () => {
    testApi.current.assetsLoading = true;
    await renderScreen(<AssetScreen />);
    await fireEvent.press(await screen.findByRole('button', { name: 'Report a fault' }));
    await fireEvent.changeText(screen.getByLabelText('What is wrong'), 'Leak');
    await fireEvent.press(screen.getByRole('button', { name: 'Send report' }));
    expect(await screen.findByText('The assets are still being loaded. Try again in a few seconds.')).toBeOnTheScreen();

    testApi.current.assetsLoading = false;
    await fireEvent.press(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText(/Reported as WO-/)).toBeOnTheScreen();
  });

  it('is not offered without permission to raise requests', async () => {
    mockCanReport = false;
    await renderScreen(<AssetScreen />);
    await screen.findByText('Chiller CH-2');
    expect(screen.queryByRole('button', { name: 'Report a fault' })).toBeNull();
  });
});

describe('Scan', () => {
  it('finds an asset by its typed tag and opens it', async () => {
    await renderScreen(<ScanScreen />);
    expect(screen.getByRole('button', { name: 'Find asset' })).toBeDisabled();
    expect(screen.getByText('Type the code printed under the QR tag first.')).toBeOnTheScreen();

    await fireEvent.changeText(screen.getByLabelText('Asset tag'), 'inv-00417');
    await fireEvent.press(screen.getByRole('button', { name: 'Find asset' }));

    expect(await screen.findByText('Chiller CH-2')).toBeOnTheScreen();
    expect(mockRouter.push).toHaveBeenCalledWith('/asset/a-417');
  });

  it('looks up a scanned QR code that holds a link', async () => {
    await renderScreen(<ScanScreen />);
    await fireEvent(screen.getByTestId('camera'), 'barcodeScanned', { type: 'qr', data: 'https://acme.inventra.app/a/INV-00102' });
    expect(await screen.findByText('Fire pump FP-1')).toBeOnTheScreen();
    expect(mockRouter.push).toHaveBeenCalledWith('/asset/a-102');
  });

  it('says plainly when no asset at my sites has the tag', async () => {
    await renderScreen(<ScanScreen />);
    await fireEvent.changeText(screen.getByLabelText('Asset tag'), 'INV-99999');
    await fireEvent.press(screen.getByRole('button', { name: 'Find asset' }));
    expect(await screen.findByText(/No asset with tag INV-99999 at your sites/)).toBeOnTheScreen();
    expect(mockRouter.push).not.toHaveBeenCalled();
  });

  it('falls back to typing when camera access is off', async () => {
    mockPermission = { granted: false, canAskAgain: false };
    await renderScreen(<ScanScreen />);
    expect(screen.getByText(/Camera access is off for Inventra/)).toBeOnTheScreen();
    expect(screen.getByLabelText('Asset tag')).toBeOnTheScreen();
  });
});

describe('Asset detail', () => {
  beforeEach(() => {
    mockParams = { id: 'a-417' };
  });

  it('shows the asset, its status with meaning, fields and documents', async () => {
    await renderScreen(<AssetScreen />);
    expect(await screen.findByText('Chiller CH-2')).toBeOnTheScreen();
    expect(screen.getByLabelText('Needs attention')).toBeOnTheScreen();
    expect(screen.getByText('850 kW')).toBeOnTheScreen();
    expect(screen.getByText('1 Jun 2021')).toBeOnTheScreen();
    expect(await screen.findByText('CH-2 service manual.pdf')).toBeOnTheScreen();

    await fireEvent.press(screen.getByRole('button', { name: 'Open CH-2 service manual.pdf' }));
    await waitFor(() => expect(WebBrowser.openBrowserAsync).toHaveBeenCalledWith('https://example.com/sample-documents/d-1'));
  });

  it('says so when the asset is not at my sites', async () => {
    mockParams = { id: 'elsewhere' };
    await renderScreen(<AssetScreen />);
    expect(await screen.findByText('Asset not found')).toBeOnTheScreen();
  });

  it('keeps a photo on the phone without signal and uploads it later', async () => {
    mockShot = { canceled: false, assets: [{ uri: 'blob:photo', mimeType: 'image/jpeg', fileSize: 1_000_000 }] };
    const { queue } = await renderScreen(<AssetScreen />);
    await screen.findByText('CH-2 service manual.pdf');
    testApi.assets.online = false;

    await fireEvent.press(screen.getByRole('button', { name: 'Add a photo' }));
    expect(await screen.findByText(/Offline: 1 change saved on this phone/)).toBeOnTheScreen();
    expect(screen.getByText('Saved on this phone. It will upload when there is signal.')).toBeOnTheScreen();

    testApi.assets.online = true;
    await queue.flush(send());
    await waitFor(() => expect(screen.queryByText(/Offline:/)).toBeNull());
    expect(await screen.findByText(/^INV-00417-.*\.jpg$/)).toBeOnTheScreen();
  });

  it('shows the server’s sentence when it refuses the photo', async () => {
    mockShot = { canceled: false, assets: [{ uri: 'blob:photo', mimeType: 'image/jpeg', fileSize: 1_000_000 }] };
    jest.spyOn(testApi.assets, 'uploadDocument').mockRejectedValueOnce(new RefusedError('This asset is retired, so documents can’t be added.', 409));
    await renderScreen(<AssetScreen />);
    await screen.findByText('CH-2 service manual.pdf');
    await fireEvent.press(screen.getByRole('button', { name: 'Add a photo' }));
    expect(await screen.findByText('This asset is retired, so documents can’t be added.')).toBeOnTheScreen();
  });
});

describe('Parts on a job', () => {
  beforeEach(() => {
    mockParams = { id: 'wo-2' };
    testApi.current.officeSets('wo-2', { status: 'in_progress' });
  });

  async function planBelt(quantity: string) {
    await fireEvent.press(await screen.findByRole('button', { name: 'Add a part' }));
    await fireEvent.changeText(screen.getByLabelText('Search parts'), 'mount');
    await fireEvent.press(await screen.findByRole('button', { name: 'PRT-0881: Fan motor mount kit' }));
    await fireEvent.press(await screen.findByRole('button', { name: 'Main store: 4 each free' }));
    await fireEvent.changeText(screen.getByLabelText('Quantity (each)'), quantity);
  }

  it('says when nothing is planned yet', async () => {
    await renderScreen(<JobDetailScreen />);
    expect(await screen.findByText(/No parts planned yet/)).toBeOnTheScreen();
  });

  it('plans a part: search, store with free stock, whole quantity', async () => {
    await renderScreen(<JobDetailScreen />);
    await planBelt('1.5');
    expect(screen.getByRole('button', { name: 'Plan part' })).toBeDisabled();
    expect(screen.getByText('Use a whole number, like 2.')).toBeOnTheScreen();
    await fireEvent.changeText(screen.getByLabelText('Quantity (each)'), '5');
    expect(screen.getByText('Only 4 each are free in Main store. Plan less or choose another store.')).toBeOnTheScreen();
    await fireEvent.changeText(screen.getByLabelText('Quantity (each)'), '2');
    await fireEvent.press(screen.getByRole('button', { name: 'Plan part' }));

    expect(await screen.findByText('Fan motor mount kit')).toBeOnTheScreen();
    await waitFor(async () => expect((await testApi.inventory.workOrderParts('wo-2')).lines).toHaveLength(1));
    expect(await screen.findByText('Planned 2 each')).toBeOnTheScreen();
  });

  it('records the used quantity, and 0 releases the part', async () => {
    await testApi.inventory.send({ kind: 'part.plan', workOrderId: 'wo-2', number: 'WO-000102', localId: 'x', part: { id: 'p-881', number: 'PRT-0881', name: 'Fan motor mount kit', unit: 'each' }, store: { id: 'st-main', name: 'Main store', siteId: 'site-tower-b' }, quantity: 2 });
    await renderScreen(<JobDetailScreen />);
    await fireEvent.press(await screen.findByRole('button', { name: 'Record used' }));
    await fireEvent.changeText(screen.getByLabelText('Quantity of Fan motor mount kit used (each)'), '3');
    expect(screen.getByText('Used can be at most the planned 2 each. Plan more first.')).toBeOnTheScreen();
    await fireEvent.changeText(screen.getByLabelText('Quantity of Fan motor mount kit used (each)'), '0');
    await fireEvent.press(screen.getByRole('button', { name: 'Save (releases the part)' }));
    expect(await screen.findByLabelText('Released')).toBeOnTheScreen();
    await waitFor(async () => expect((await testApi.inventory.workOrderParts('wo-2')).lines[0]?.state).toBe('released'));
  });

  it('removes a line', async () => {
    await testApi.inventory.send({ kind: 'part.plan', workOrderId: 'wo-2', number: 'WO-000102', localId: 'x', part: { id: 'p-120', number: 'PRT-0120', name: 'V-belt A42', unit: 'each' }, store: { id: 'st-main', name: 'Main store', siteId: 'site-tower-b' }, quantity: 1 });
    await renderScreen(<JobDetailScreen />);
    await fireEvent.press(await screen.findByRole('button', { name: 'Remove' }));
    await waitFor(() => expect(screen.queryByText('V-belt A42')).toBeNull());
    await waitFor(async () => expect((await testApi.inventory.workOrderParts('wo-2')).lines).toHaveLength(0));
  });

  it('shows why parts can’t be planned', async () => {
    testApi.inventory.cannotPlanReason = 'This job is completed, so parts can no longer be planned.';
    await renderScreen(<JobDetailScreen />);
    expect(await screen.findByText('This job is completed, so parts can no longer be planned.')).toBeOnTheScreen();
    expect(screen.getByRole('button', { name: 'Add a part' })).toBeDisabled();
  });

  it('queues a plan without signal, keeps it unchangeable until sent, then sends it', async () => {
    const { queue } = await renderScreen(<JobDetailScreen />);
    await planBelt('1');
    testApi.inventory.online = false;
    await fireEvent.press(screen.getByRole('button', { name: 'Plan part' }));
    expect(await screen.findByText(/Offline: 1 change saved on this phone/)).toBeOnTheScreen();
    expect(screen.getByText(/Planned 1 each · saved on this phone/)).toBeOnTheScreen();
    expect(screen.getAllByText('This part is saved on this phone. You can change it once it has been sent to the office.').length).toBeGreaterThan(0);

    testApi.inventory.online = true;
    await queue.flush(send());
    await waitFor(() => expect(screen.queryByText(/Offline:/)).toBeNull());
    expect((await testApi.inventory.workOrderParts('wo-2')).lines).toHaveLength(1);
  });

  it('shows "Only X are free" from the server for review when stock ran out meanwhile', async () => {
    const { queue } = await renderScreen(<JobDetailScreen />);
    await planBelt('4');
    testApi.inventory.online = false;
    await fireEvent.press(screen.getByRole('button', { name: 'Plan part' }));
    await screen.findByText(/Offline: 1 change/);
    // Someone else planned 3 from the store while the phone had no signal.
    testApi.inventory.online = true;
    await testApi.inventory.send({ kind: 'part.plan', workOrderId: 'wo-1', number: 'WO-000101', localId: 'y', part: { id: 'p-881', number: 'PRT-0881', name: 'Fan motor mount kit', unit: 'each' }, store: { id: 'st-main', name: 'Main store', siteId: 'site-tower-b' }, quantity: 3 });
    await queue.flush(send());

    expect(await screen.findByText('Review this job')).toBeOnTheScreen();
    expect(screen.getAllByText(/Only 1 each Fan motor mount kit are free in Main store/).length).toBeGreaterThan(0);
  });
});

describe('Scan a part label', () => {
  it('opens the part when the code is a part number', async () => {
    await renderScreen(<ScanScreen />);
    await fireEvent(screen.getByTestId('camera'), 'barcodeScanned', { type: 'qr', data: 'PRT-0881' });
    expect(await screen.findByText('Fan motor mount kit')).toBeOnTheScreen();
    expect(mockRouter.push).toHaveBeenCalledWith('/part/p-881');
  });

  it('shows the part with its stock per store', async () => {
    mockParams = { id: 'p-881' };
    await renderScreen(<PartScreen />);
    expect(await screen.findByText('Fan motor mount kit')).toBeOnTheScreen();
    expect(screen.getByText('Main store')).toBeOnTheScreen();
    expect(screen.getByText('4 each free')).toBeOnTheScreen();
    expect(screen.getByText('6 each on hand · 2 each kept for jobs · bin A-03')).toBeOnTheScreen();
    expect(screen.getByText('Van 3')).toBeOnTheScreen();
  });
});
