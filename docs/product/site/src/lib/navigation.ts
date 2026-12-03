export const basePath = process.env.NEXT_PUBLIC_BASE_PATH ?? '/sounding'

export function normalizePathname(pathname: string) {
  const withoutBase = pathname.startsWith(basePath)
    ? pathname.slice(basePath.length)
    : pathname
  return withoutBase.replace(/\/+$/, '') || '/'
}

export function routeHref(pathname: string) {
  const normalized = normalizePathname(pathname)
  return normalized === '/' ? '/' : `${normalized}/`
}

export interface NavLink {
  title: string
  href: string
  // Off the main reading path: the footer leads from `previous` to `next` instead of the neighbouring pages.
  optional?: boolean
  previous?: string
  next?: string
}

export const navigation: Array<{ title: string; links: Array<NavLink> }> = [
  {
    title: 'Get started',
    links: [
      { title: 'What is Sounding?', href: '/' },
      { title: 'Getting started', href: '/get-started/getting-started' },
      {
        title: 'Monitor containers and hosts',
        href: '/get-started/monitor-containers-and-hosts',
      },
      {
        title: 'Try the Docker demo',
        href: '/get-started/docker-demo',
        optional: true,
        previous: '/get-started/getting-started',
        next: '/deployment/docker-compose',
      },
      {
        title: 'Try the Kubernetes demo',
        href: '/get-started/kubernetes-demo',
        optional: true,
        previous: '/get-started/getting-started',
        next: '/deployment/kubernetes',
      },
    ],
  },
  {
    title: 'Dashboard',
    links: [
      {
        title: 'Find your way around',
        href: '/dashboard/find-your-way-around',
      },
      { title: 'Investigate CPU', href: '/dashboard/investigate-cpu' },
      {
        title: 'Investigate memory',
        href: '/dashboard/investigate-memory',
      },
      { title: 'Investigate disk', href: '/dashboard/investigate-disk' },
      {
        title: 'Investigate network',
        href: '/dashboard/investigate-network',
      },
      { title: 'Capture packets', href: '/dashboard/capture-packets' },
      { title: 'Monitor GPUs', href: '/dashboard/monitor-gpus' },
      {
        title: 'Processes, events, and output',
        href: '/dashboard/processes-events-and-output',
      },
    ],
  },
  {
    title: 'AI assistants',
    links: [
      {
        title: 'Connect an AI assistant',
        href: '/ai-assistants/connect-an-ai-assistant',
      },
      {
        title: 'What Sounding provides',
        href: '/ai-assistants/what-sounding-provides',
      },
      {
        title: 'Tutorial: find a memory leak',
        href: '/ai-assistants/tutorial-find-a-memory-leak',
      },
      { title: 'Set up a local model', href: '/ai-assistants/set-up-a-local-model' },
    ],
  },
  {
    title: 'Deployment',
    links: [
      { title: 'Docker Compose', href: '/deployment/docker-compose' },
      { title: 'Kubernetes', href: '/deployment/kubernetes' },
      { title: 'Aspire', href: '/deployment/aspire' },
    ],
  },
  {
    title: 'Operate',
    links: [
      { title: 'Set up the database', href: '/operate/set-up-the-database' },
      {
        title: 'Show host details',
        href: '/operate/show-host-network-disk-and-gpu',
      },
      {
        title: 'Allow packet inspection and process details',
        href: '/operate/allow-packet-inspection-and-process-details',
      },
      { title: 'Use your OpenTelemetry tools', href: '/operate/opentelemetry-tools' },
      { title: 'Secure Sounding', href: '/operate/secure-sounding' },
      { title: 'Upgrade Sounding', href: '/operate/upgrade-sounding' },
      { title: 'Remove Sounding', href: '/operate/remove-sounding' },
    ],
  },
  {
    title: 'Concepts',
    links: [
      { title: 'How Sounding works', href: '/concepts/how-sounding-works' },
      { title: 'Sounding on Kubernetes', href: '/concepts/kubernetes' },
      {
        title: 'Hosts and containers',
        href: '/concepts/hosts-and-containers',
      },
      { title: 'Samples and history', href: '/concepts/samples-and-history' },
      { title: 'Limits and capacity', href: '/concepts/limits-and-capacity' },
    ],
  },
  {
    title: 'Reference',
    links: [
      { title: 'Configuration', href: '/reference/configuration' },
      { title: 'REST API', href: '/reference/api' },
      { title: 'Events', href: '/reference/events' },
      { title: 'Metrics', href: '/reference/metrics' },
    ],
  },
  {
    title: 'Troubleshooting',
    links: [
      { title: 'Troubleshoot Sounding', href: '/troubleshooting/troubleshoot' },
      { title: 'Frequently asked questions', href: '/troubleshooting/faq' },
    ],
  },
]
