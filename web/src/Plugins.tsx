import { FileSymlink, Radar } from 'lucide-react'
import { useSnapshot, useTaskActive } from './bridge'
import { useWorkspace } from './workspace'
import { icons } from './WorkflowRows'
import { utilityKinds } from './workflowPlan'
import { t } from './text'
import './plugins.css'

const kinds = ['patrol', 'farm', ...utilityKinds, 'convert', 'overlay'] as const

export default function Plugins() {
  const { disabledPlugins, togglePlugin, starting } = useWorkspace()
  const locked = useTaskActive() || starting
  const overlay = useSnapshot()?.overlayOptions?.enabled
  return <div className="page page-scroll plugins">
    <p>{t('plugins.manage')}</p>
    <div className="plugin-grid">{kinds.map(id => {
      const Icon = id === 'overlay' ? Radar : id === 'convert' ? FileSymlink : icons[id]
      const on = !disabledPlugins.includes(id)
      return <section key={id} className="panel panel-section stack">
        <div className="caption"><h2 className="h-stack"><Icon size={20}/>{t('task.' + id)}</h2>
          <label className="switch-field">{t(on ? 'plugins.on' : 'plugins.off')}
            <input role="switch" type="checkbox" checked={on} disabled={locked || (id === 'overlay' && on && overlay)}
              aria-label={t('task.' + id)} onChange={() => togglePlugin(id)} /></label></div>
        <p>{t('wf.hint.' + id)}</p>
      </section>
    })}</div>
    {locked && <p>{t('plugins.locked')}</p>}
  </div>
}
